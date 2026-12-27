using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Backup;

public class BackupService
{
    private readonly BackupMetadataStore _store;

    public BackupService(BackupMetadataStore store)
    {
        _store = store;
    }

    public static string BackupDirectory => Path.Combine(AppContext.BaseDirectory, "Backups");

    public async Task<BackupMetadata> CreateBackupAsync(
        DomainSession session,
        BackupOptions options,
        Action<string>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(BackupDirectory);

        var scanStartUtc = DateTime.UtcNow;
        var metadata = new BackupMetadata
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = scanStartUtc.ToString("O"),
            ScanStartUtc = scanStartUtc.ToString("O"),
            TargetOu = options.TargetOu,
            BackupType = options.Type.ToString(),
            Operator = string.IsNullOrWhiteSpace(options.Operator) ? Environment.UserName : options.Operator,
            Status = "Success"
        };

		var all = new List<Dictionary<string, string>>();
        var deletedCount = 0;

        try
        {
            var type = options.Type;
            BackupMetadata? parent = null;
            string sinceFilter = "";

            if (type == BackupType.Incremental)
            {
                parent = _store.GetLatestSuccessfulBackup();
                if (parent == null)
                {
                    type = BackupType.Full;
                }
                else
                {
                    sinceFilter = !string.IsNullOrWhiteSpace(parent.LastWhenChanged)
                        ? parent.LastWhenChanged
                        : ToGeneralizedUtc(parent.ScanStartUtc);
                    if (string.IsNullOrWhiteSpace(sinceFilter)) type = BackupType.Full;
                }
            }

            metadata.BackupType = type.ToString();
            metadata.ParentBackupId = type == BackupType.Incremental ? parent?.Id : null;

            var baseDn = session.Profile.EffectiveBaseDn;
            var baseFilter = "(|(objectClass=user)(objectClass=computer)(objectClass=group)(objectClass=organizationalUnit))";
            var activeFilter = type == BackupType.Incremental && !string.IsNullOrWhiteSpace(sinceFilter)
                ? $"(&{baseFilter}(whenChanged>={sinceFilter}))"
                : baseFilter;

            progress?.Invoke("正在扫描活动目录对象...");

            await session.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(options.TargetOu, activeFilter, SearchScope.Subtree, "*");
                req.Controls.Add(new PageResultRequestControl(1000));

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var resp = (SearchResponse)conn.SendRequest(req);
                    foreach (SearchResultEntry entry in resp.Entries)
                    {
                        var obj = ExtractAttributes(entry);
                        all.Add(obj);
                    }

                    progress?.Invoke($"正在备份：已扫描 {all.Count} 个对象...");

                    var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                    if (page == null || page.Cookie.Length == 0) break;
                    req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                }

                return true;
            }, ct);

            progress?.Invoke("正在检查已删除对象（回收站墓碑）...");

            try
            {
                await session.ExecuteAsync(conn =>
                {
                    var tombFilter = type == BackupType.Incremental && !string.IsNullOrWhiteSpace(sinceFilter)
                        ? $"(&(isDeleted=TRUE)(whenChanged>={sinceFilter}))"
                        : "(isDeleted=TRUE)";

                    var treq = new SearchRequest(
                        $"CN=Deleted Objects,{baseDn}",
                        tombFilter,
                        SearchScope.Subtree,
                        "distinguishedName", "name", "objectGUID", "whenChanged", "lastKnownParent", "objectClass");
                    treq.Controls.Add(new ShowDeletedControl());
                    treq.Controls.Add(new PageResultRequestControl(1000));

                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        var resp = (SearchResponse)conn.SendRequest(treq);
                        foreach (SearchResultEntry entry in resp.Entries)
                        {
                            all.Add(ExtractTombstoneAttributes(entry));
                            deletedCount++;
                        }

                        var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                        if (page == null || page.Cookie.Length == 0) break;
                        treq.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                    }
                    return true;
                }, ct);
            }
            catch (Exception ex)
            {
                // 回收站读取可能因权限失败，不影响活动对象备份
                Serilog.Log.Warning(ex, "读取回收站对象失败，已跳过（不影响活动对象备份）");
            }

            var prefix = type == BackupType.Incremental ? "Backup_Inc_" : "Backup_";
            var fileName = $"{prefix}{DateTime.Now:yyyyMMdd_HHmmss_fff}.json";
            var filePath = Path.Combine(BackupDirectory, fileName);

            var json = JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(filePath, json, ct);

            metadata.FileName = fileName;
            metadata.FilePath = filePath;
            metadata.ObjectCount = all.Count;
            metadata.DeletedCount = deletedCount;
            metadata.LastWhenChanged = scanStartUtc
                .ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".0Z";
            metadata.Status = "Success";

            _store.Insert(metadata);
            progress?.Invoke("备份完成。");
            return metadata;
        }
        catch (Exception ex)
        {
            metadata.Status = "Failed";
            metadata.ErrorMessage = ex.Message;
            metadata.ObjectCount = all.Count;
            metadata.DeletedCount = deletedCount;
            _store.Insert(metadata);
            throw;
        }
    }

    public async Task<List<Dictionary<string, string>>> LoadEffectiveSnapshotAsync(BackupMetadata metadata)
    {
        var chain = new List<BackupMetadata>();
        var current = metadata;
        var guard = 0;

        while (current != null && guard++ < 100)
        {
            chain.Add(current);
            if (string.IsNullOrWhiteSpace(current.ParentBackupId)) break;
            current = _store.GetById(current.ParentBackupId);
        }

        chain.Reverse();

        var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in chain)
        {
            var list = await LoadSnapshotFileAsync(item.FilePath);
            foreach (var obj in list)
            {
                var key = GetValue(obj, "__guid");
                if (string.IsNullOrWhiteSpace(key)) key = GetValue(obj, "__dn");
                if (string.IsNullOrWhiteSpace(key)) continue;
                map[key] = obj;
            }
        }

        return map.Values.ToList();
    }

    public async Task<List<Dictionary<string, string>>> LoadSnapshotFileAsync(string filePath)
    {
        var text = await File.ReadAllTextAsync(filePath);
        var list = new List<Dictionary<string, string>>();
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var obj = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in el.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Array)
                {
                    var vals = prop.Value.EnumerateArray()
                        .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText())
                        .Where(x => x != null)
                        .ToList();
                    obj[prop.Name] = string.Join(" | ", vals);
                }
                else if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    obj[prop.Name] = prop.Value.GetString() ?? "";
                }
                else
                {
                    obj[prop.Name] = prop.Value.GetRawText();
                }
            }
            list.Add(obj);
        }
        return list;
    }

    public static string GetValue(Dictionary<string, string> obj, string key)
    {
        return obj.TryGetValue(key, out var v) ? v ?? "" : "";
    }

    public static string InferObjectClass(Dictionary<string, string> obj)
    {
        var oc = GetValue(obj, "objectClass");
        if (string.IsNullOrWhiteSpace(oc)) oc = GetValue(obj, "__objectClass");

        if (oc.Contains("organizationalUnit", StringComparison.OrdinalIgnoreCase)) return "OU";
        if (oc.Contains("computer", StringComparison.OrdinalIgnoreCase)) return "计算机";
        if (oc.Contains("group", StringComparison.OrdinalIgnoreCase)) return "组";
        if (oc.Contains("user", StringComparison.OrdinalIgnoreCase)) return "用户";

        if (!string.IsNullOrWhiteSpace(GetValue(obj, "groupType"))) return "组";
        if (!string.IsNullOrWhiteSpace(GetValue(obj, "userAccountControl")))
            return !string.IsNullOrWhiteSpace(GetValue(obj, "operatingSystem")) ? "计算机" : "用户";

        var dn = GetValue(obj, "__dn");
        if (dn.StartsWith("OU=", StringComparison.OrdinalIgnoreCase)) return "OU";

        return "未知";
    }

    private static Dictionary<string, string> ExtractAttributes(SearchResultEntry entry)
    {
        var obj = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string attrName in entry.Attributes.AttributeNames)
        {
            try
            {
                if (attrName.Equals("objectGUID", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = entry.Attributes[attrName].GetValues(typeof(byte[]));
                    if (bytes.Length > 0 && bytes[0] is byte[] gb && gb.Length == 16)
                    {
                        var guid = new Guid(gb).ToString();
                        obj["objectGUID"] = guid;
                        obj["__guid"] = guid;
                    }
                }
                else if (attrName.Equals("objectSid", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = entry.Attributes[attrName].GetValues(typeof(byte[]));
                    if (bytes.Length > 0 && bytes[0] is byte[] sb)
                        obj[attrName] = BitConverter.ToString(sb).Replace("-", "");
                }
                else
                {
                    var vals = entry.Attributes[attrName].GetValues(typeof(string)).Cast<string>().ToList();
                    if (vals.Count > 0) obj[attrName] = string.Join(" | ", vals);
                }
            }
            catch
            {
                try
                {
                    var bytes = entry.Attributes[attrName].GetValues(typeof(byte[]));
                    if (bytes.Length > 0 && bytes[0] is byte[] b)
                        obj[attrName] = BitConverter.ToString(b).Replace("-", "");
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "提取 byte[] 属性失败");
                }
            }
        }

        obj["__dn"] = entry.DistinguishedName;
        obj["__name"] = GetFirst(entry, "name") ?? RdnValue(entry.DistinguishedName);
        obj["__sAMAccountName"] = GetFirst(entry, "sAMAccountName");
        obj["__whenChanged"] = GetFirst(entry, "whenChanged");
        obj["__isDeleted"] = "FALSE";
        if (!obj.ContainsKey("objectGUID") && obj.ContainsKey("__guid"))
            obj["objectGUID"] = obj["__guid"];

        return obj;
    }

    private static Dictionary<string, string> ExtractTombstoneAttributes(SearchResultEntry entry)
    {
        var obj = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        obj["__dn"] = entry.DistinguishedName;
        obj["__tombstoneDn"] = entry.DistinguishedName;
        obj["__isDeleted"] = "TRUE";

        foreach (string attrName in entry.Attributes.AttributeNames)
        {
            try
            {
                if (attrName.Equals("objectGUID", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = entry.Attributes[attrName].GetValues(typeof(byte[]));
                    if (bytes.Length > 0 && bytes[0] is byte[] gb && gb.Length == 16)
                    {
                        var guid = new Guid(gb).ToString();
                        obj["objectGUID"] = guid;
                        obj["__guid"] = guid;
                    }
                    continue;
                }

                var vals = entry.Attributes[attrName].GetValues(typeof(string)).Cast<string>().ToList();
                if (vals.Count > 0) obj[attrName] = string.Join(" | ", vals);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "提取 Tombstone 属性失败");
            }
        }

        var name = GetFirst(entry, "name") ?? RdnValue(entry.DistinguishedName);
        var lastKnownParent = GetFirst(entry, "lastKnownParent");
        var oc = obj.TryGetValue("objectClass", out var ocv) ? ocv : "";

        obj["__name"] = name;
        obj["__objectClass"] = oc;
        obj["__whenChanged"] = GetFirst(entry, "whenChanged");

        if (!string.IsNullOrWhiteSpace(lastKnownParent) && !string.IsNullOrWhiteSpace(name))
        {
            var prefix = oc.Contains("organizationalUnit", StringComparison.OrdinalIgnoreCase) ? "OU" : "CN";
            obj["__origDn"] = $"{prefix}={name},{lastKnownParent}";
        }

        return obj;
    }

    private static string GetFirst(SearchResultEntry entry, string attr)
    {
        try
        {
            return entry.Attributes[attr]?[0]?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string RdnValue(string dn)
    {
        if (string.IsNullOrWhiteSpace(dn)) return "";
        var first = dn.Split(',')[0];
        var idx = first.IndexOf('=');
        return idx >= 0 ? first[(idx + 1)..] : first;
    }

    public static string ToGeneralizedUtc(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
            return dt.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".0Z";
        return value;
    }
}