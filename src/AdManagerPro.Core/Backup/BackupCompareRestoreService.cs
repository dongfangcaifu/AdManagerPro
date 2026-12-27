using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Backup;

public class BackupCompareService
{
    public async Task<BackupCompareReport> CompareAsync(
        DomainSession session,
        IReadOnlyList<Dictionary<string, string>> snapshot,
        Action<string>? progress,
        CancellationToken ct)
    {
        var report = new BackupCompareReport { TotalCount = snapshot.Count };
        var total = snapshot.Count;
        var current = 0;

        await session.ExecuteAsync(conn =>
        {
            foreach (var obj in snapshot)
            {
                ct.ThrowIfCancellationRequested();
                current++;
                if (current % 10 == 0 || current == total)
                    progress?.Invoke($"正在比对：{current}/{total} 个对象...");

                var sourceDn = BackupService.GetValue(obj, "__dn");
                var isDeleted = BackupService.GetValue(obj, "__isDeleted")
                    .Equals("TRUE", StringComparison.OrdinalIgnoreCase);
                var objClass = BackupService.InferObjectClass(obj);
                var name = BackupService.GetValue(obj, "__name");
                var guid = BackupService.GetValue(obj, "objectGUID");
                if (string.IsNullOrWhiteSpace(guid)) guid = BackupService.GetValue(obj, "__guid");
                var sam = BackupService.GetValue(obj, "sAMAccountName");
                if (string.IsNullOrWhiteSpace(sam)) sam = BackupService.GetValue(obj, "__sAMAccountName");

                if (isDeleted)
                {
                    var tomb = BackupLdapHelper.FindTombstone(conn, session.Profile.EffectiveBaseDn, obj);
                    var displayDn = BackupService.GetValue(obj, "__origDn");
                    if (string.IsNullOrWhiteSpace(displayDn)) displayDn = sourceDn;
                    if (string.IsNullOrWhiteSpace(name)) name = BackupLdapHelper.RdnValue(displayDn);

                    if (tomb != null)
                    {
                        report.TombstoneCount++;
                        report.Items.Add(new BackupCompareItem
                        {
                            SourceDn = sourceDn,
                            Dn = displayDn,
                            Name = name,
                            ObjectClass = objClass,
                            Status = "墓碑复活",
                            DifferenceDetail = "对象位于回收站，可执行墓碑复活",
                            DiffAttributes = new List<string> { "墓碑复活" },
                            IsDeletedObject = true,
                            TombstoneDn = tomb.DistinguishedName,
                            Guid = guid,
                            SamAccountName = sam
                        });
                    }
                    else
                    {
                        report.NewCount++;
                        report.Items.Add(new BackupCompareItem
                        {
                            SourceDn = sourceDn,
                            Dn = displayDn,
                            Name = name,
                            ObjectClass = objClass,
                            Status = "待新增(墓碑期外)",
                            DifferenceDetail = "墓碑期外，按备份重建",
                            DiffAttributes = new List<string> { "重建" },
                            IsDeletedObject = true,
                            Guid = guid,
                            SamAccountName = sam
                        });
                    }
                    continue;
                }

                if (string.IsNullOrWhiteSpace(sourceDn)) continue;
                var adEntry = BackupLdapHelper.FindEntry(conn, session.Profile.EffectiveBaseDn, obj, sourceDn);
                if (string.IsNullOrWhiteSpace(name)) name = BackupLdapHelper.RdnValue(sourceDn);

                if (adEntry == null)
                {
                    report.NewCount++;
                    report.Items.Add(new BackupCompareItem
                    {
                        SourceDn = sourceDn,
                        Dn = sourceDn,
                        Name = name,
                        ObjectClass = objClass,
                        Status = "待新增",
                        DifferenceDetail = "AD 中不存在",
                        DiffAttributes = new List<string> { "新增" },
                        Guid = guid,
                        SamAccountName = sam
                    });
                    continue;
                }

                var diffs = BackupLdapHelper.GetDifferenceAttributes(obj, adEntry, sourceDn);
                if (diffs.Count > 0)
                {
                    report.DiffCount++;
                    report.Items.Add(new BackupCompareItem
                    {
                        SourceDn = sourceDn,
                        Dn = sourceDn,
                        Name = name,
                        ObjectClass = objClass,
                        Status = "有差异",
                        DifferenceDetail = string.Join(", ", diffs.Take(6)) + (diffs.Count > 6 ? "..." : ""),
                        DiffAttributes = diffs,
                        Guid = guid,
                        SamAccountName = sam
                    });
                }
                else
                {
                    report.SameCount++;
                }
            }
            return true;
        }, ct);

        report.Summary = $"解析 {report.TotalCount} 个对象：待新增 {report.NewCount}，墓碑复活 {report.TombstoneCount}，有差异 {report.DiffCount}，忽略无差异 {report.SameCount}。";
        return report;
    }
}

public class BackupRestoreService
{
    private readonly BackupMetadataStore _store;

    public BackupRestoreService(BackupMetadataStore store)
    {
        _store = store;
    }

    public async Task<RestoreReport> RestoreAsync(
        DomainSession session,
        IReadOnlyList<Dictionary<string, string>> snapshot,
        List<BackupCompareItem> targets,
        RestoreOptions options,
        string backupId,
        Action<string>? progress,
        CancellationToken ct)
    {
        var report = new RestoreReport();
        var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var obj in snapshot)
        {
            var dn = BackupService.GetValue(obj, "__dn");
            if (!string.IsNullOrWhiteSpace(dn)) map[dn] = obj;
        }

        if (options.Simulate)
        {
            report.Simulated = true;
            report.SkippedCount = targets.Count;
            foreach (var t in targets)
            {
                report.Details.Add(new RestoreDetail
                {
                    Dn = t.Dn,
                    Name = t.Name,
                    Status = "演练",
                    Message = "演练模式：未写入 AD"
                });
            }
            report.Summary = $"演练模式：将处理 {targets.Count} 个对象，未写入 AD。";
            SaveHistory(report, options, backupId);
            return report;
        }

        var ordered = targets
            .OrderBy(t => Rank(BackupService.InferObjectClass(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["objectClass"] = t.ObjectClass
            })))
            .ToList();

        var total = ordered.Count;
        var current = 0;

        await session.ExecuteAsync(conn =>
        {
            foreach (var t in ordered)
            {
                ct.ThrowIfCancellationRequested();
                current++;
                if (current % 10 == 0 || current == total)
                    progress?.Invoke($"正在恢复：{current}/{total} 个对象...");

                if (!map.TryGetValue(t.SourceDn, out var obj))
                {
                    if (!map.TryGetValue(t.Dn, out obj))
                    {
                        report.FailCount++;
                        report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "失败", Message = "备份快照中未找到对象" });
                        continue;
                    }
                }

                try
                {
                    if (t.Status.StartsWith("待新增"))
                    {
                        var created = CreateObject(conn, session, obj, t, options, out var msg, out var skipped);
                        if (skipped)
                        {
                            report.SkippedCount++;
                            report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "跳过", Message = msg });
                        }
                        else if (created)
                        {
                            PostCreateUserOrComputer(conn, obj, t, options, report, out var postMsg);
                            report.SuccessCount++;
                            report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "成功", Message = postMsg });
                        }
                    }
                    else if (t.Status == "墓碑复活")
                    {
                        var revived = ReviveTombstone(conn, obj, t, options, out var msg, out var skipped);
                        if (skipped)
                        {
                            report.SkippedCount++;
                            report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "跳过", Message = msg });
                        }
                        else if (revived)
                        {
                            report.SuccessCount++;
                            report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "成功", Message = msg });
                        }
                    }
                    else if (t.Status.StartsWith("有差异"))
                    {
                        if (options.ConflictPolicy == BackupConflictPolicy.Skip)
                        {
                            report.SkippedCount++;
                            report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "跳过", Message = "冲突策略为跳过" });
                            continue;
                        }

                        var entry = BackupLdapHelper.FindEntry(conn, session.Profile.EffectiveBaseDn, obj, t.SourceDn);
                        if (entry == null)
                        {
                            report.FailCount++;
                            report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "失败", Message = "AD 中未找到对象" });
                            continue;
                        }

                        var msg = ApplyBusinessAttributes(conn, entry.DistinguishedName, obj, t.DiffAttributes, options);
                        report.SuccessCount++;
                        report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "成功", Message = msg });
                    }
                    else
                    {
                        report.SkippedCount++;
                    }
                }
                catch (Exception ex)
                {
                    report.FailCount++;
                    report.Details.Add(new RestoreDetail { Dn = t.Dn, Name = t.Name, Status = "失败", Message = ex.Message });
                }
            }

            // 组成员关系重建
            foreach (var t in ordered.Where(x => BackupService.InferObjectClass(map.TryGetValue(x.SourceDn, out var o) ? o : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)) == "组"))
            {
                if (!map.TryGetValue(t.SourceDn, out var obj)) continue;
                try { RestoreGroupMembers(conn, session, obj, t); }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "恢复组成员失败，已跳过该组");
                }
            }

            return true;
        }, ct);

        report.Summary = $"恢复完成：成功 {report.SuccessCount}，失败 {report.FailCount}，跳过 {report.SkippedCount}";
        if (report.CreatedUsersWithRandomPassword > 0)
            report.Summary += $"；新建用户随机初始密码并要求首次改密 {report.CreatedUsersWithRandomPassword} 个";

        SaveHistory(report, options, backupId);
        return report;
    }

    private void SaveHistory(RestoreReport report, RestoreOptions options, string backupId)
    {
        _store.InsertRestoreHistory(new BackupRestoreRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            BackupId = backupId,
            RestoredAtUtc = DateTime.UtcNow.ToString("O"),
            TargetOu = options.RestoreTargetOu,
            ConflictPolicy = options.ConflictPolicy.ToString(),
            SuccessCount = report.SuccessCount,
            FailCount = report.FailCount,
            SkippedCount = report.SkippedCount,
            Simulated = report.Simulated,
            Status = report.Simulated ? "Simulated" : (report.FailCount > 0 ? "Partial" : "Success"),
            Detail = string.Join("; ", report.Details.Take(20).Select(d => $"{d.Name}:{d.Status}-{d.Message}"))
        });
    }

    private static int Rank(string objClass)
    {
        return objClass switch
        {
            "OU" => 0,
            "组" => 1,
            "计算机" => 2,
            "用户" => 3,
            _ => 4
        };
    }

    private bool CreateObject(
        LdapConnection conn,
        DomainSession session,
        Dictionary<string, string> obj,
        BackupCompareItem target,
        RestoreOptions options,
        out string message,
        out bool skipped)
    {
        skipped = false;
        var objClass = BackupService.InferObjectClass(obj);
        var sourceDn = BackupService.GetValue(obj, "__dn");
        var name = BackupService.GetValue(obj, "__name");
        if (string.IsNullOrWhiteSpace(name)) name = BackupLdapHelper.RdnValue(sourceDn);

        var prefix = objClass == "OU" ? "OU" : "CN";
        var rdn = $"{prefix}={name}";
        var parent = "";

        if (!string.IsNullOrWhiteSpace(options.RestoreTargetOu))
            parent = options.RestoreTargetOu;
        else
        {
            var idx = sourceDn.IndexOf(',');
            if (idx >= 0) parent = sourceDn[(idx + 1)..];
        }

        if (string.IsNullOrWhiteSpace(parent)) throw new Exception("缺少目标父容器");

        var targetDn = $"{rdn},{parent}";
        if (BackupLdapHelper.Exists(conn, targetDn))
        {
            if (options.ConflictPolicy == BackupConflictPolicy.Skip)
            {
                skipped = true;
                message = "目标 DN 已存在，按策略跳过";
                return false;
            }
            if (options.ConflictPolicy == BackupConflictPolicy.Rename)
            {
                rdn = $"{prefix}={name}_Restored_{DateTime.Now:yyyyMMddHHmmss}";
                targetDn = $"{rdn},{parent}";
                if (BackupLdapHelper.Exists(conn, targetDn))
                    throw new Exception("重命名后的目标 DN 仍存在");
            }
            else
            {
                throw new Exception("目标 DN 已被其它对象占用");
            }
        }

        if (!BackupLdapHelper.Exists(conn, parent))
            throw new Exception($"父容器不存在：{parent}");

        var attrs = new List<DirectoryAttribute>();
        var objectClassValues = BackupService.GetValue(obj, "objectClass")
            .Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (objectClassValues.Count == 0)
        {
            objectClassValues = objClass switch
            {
                "用户" => new List<string> { "top", "person", "organizationalPerson", "user" },
                "组" => new List<string> { "top", "group" },
                "计算机" => new List<string> { "top", "person", "organizationalPerson", "user", "computer" },
                "OU" => new List<string> { "top", "organizationalUnit" },
                _ => new List<string> { "top" }
            };
        }
        attrs.Add(new DirectoryAttribute("objectClass", objectClassValues.ToArray()));

        var skipAttrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "objectClass", "distinguishedName", "objectGUID", "objectSid", "whenCreated", "whenChanged",
            "uSNCreated", "uSNChanged", "dSCorePropagationData", "instanceType", "replPropertyMetadata",
            "memberOf", "member", "userAccountControl", "pwdLastSet", "lastLogon", "lastLogOff",
            "lastLogonTimestamp", "logonCount", "badPwdCount", "badPasswordTime", "cn"
        };

        foreach (var kvp in obj)
        {
            if (kvp.Key.StartsWith("__") || skipAttrs.Contains(kvp.Key)) continue;
            if (string.IsNullOrWhiteSpace(kvp.Value)) continue;

            if (BackupLdapHelper.IsMultiValued(kvp.Key))
            {
                var vals = kvp.Value.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries);
                var da = new DirectoryAttribute(kvp.Key);
                foreach (var v in vals) da.Add(v);
                attrs.Add(da);
            }
            else
            {
                attrs.Add(new DirectoryAttribute(kvp.Key, kvp.Value));
            }
        }

        if (objClass == "OU")
        {
            attrs.RemoveAll(a => a.Name.Equals("ou", StringComparison.OrdinalIgnoreCase));
            attrs.Add(new DirectoryAttribute("ou", name));
        }
        else
        {
            if (!attrs.Any(a => a.Name.Equals("sAMAccountName", StringComparison.OrdinalIgnoreCase)))
            {
                var sam = BackupService.GetValue(obj, "sAMAccountName");
                if (string.IsNullOrWhiteSpace(sam)) sam = BackupService.GetValue(obj, "__sAMAccountName");
                if (string.IsNullOrWhiteSpace(sam)) sam = name;
                if (objClass == "计算机" && !sam.EndsWith("$")) sam += "$";
                if (objClass != "组" || !string.IsNullOrWhiteSpace(sam))
                    attrs.Add(new DirectoryAttribute("sAMAccountName", sam));
            }
            if (objClass == "组" && !attrs.Any(a => a.Name.Equals("groupType", StringComparison.OrdinalIgnoreCase)))
                attrs.Add(new DirectoryAttribute("groupType", "-2147483646"));
        }

        conn.SendRequest(new AddRequest(targetDn, attrs.ToArray()));
        message = $"已创建 {targetDn}";
        return true;
    }

    private void PostCreateUserOrComputer(
        LdapConnection conn,
        Dictionary<string, string> obj,
        BackupCompareItem target,
        RestoreOptions options,
        RestoreReport report,
        out string message)
    {
        var objClass = BackupService.InferObjectClass(obj);
        var sourceDn = BackupService.GetValue(obj, "__dn");
        var name = BackupService.GetValue(obj, "__name");
        if (string.IsNullOrWhiteSpace(name)) name = BackupLdapHelper.RdnValue(sourceDn);

        var parent = "";
        if (!string.IsNullOrWhiteSpace(options.RestoreTargetOu)) parent = options.RestoreTargetOu;
        else
        {
            var idx = sourceDn.IndexOf(',');
            if (idx >= 0) parent = sourceDn[(idx + 1)..];
        }

        var targetDn = $"CN={name},{parent}";
        message = "创建成功";

        if (objClass == "用户")
        {
            if (options.UseLdaps)
            {
                var pwd = "Aa1!" + Random.Shared.Next(1000, 9999);
                var modPwd = new DirectoryAttributeModification { Name = "unicodePwd", Operation = DirectoryAttributeOperation.Replace };
                modPwd.Add(Encoding.Unicode.GetBytes($"\"{pwd}\""));
                conn.SendRequest(new ModifyRequest(targetDn, modPwd));

                var modPwdLastSet = new DirectoryAttributeModification { Name = "pwdLastSet", Operation = DirectoryAttributeOperation.Replace };
                modPwdLastSet.Add("0");
                conn.SendRequest(new ModifyRequest(targetDn, modPwdLastSet));

                var backupUac = 512;
                var uacStr = BackupService.GetValue(obj, "userAccountControl");
                if (int.TryParse(uacStr, out var parsed)) backupUac = parsed;
                var finalUac = (backupUac & 0x2) != 0 ? 514 : 512;

                var modUac = new DirectoryAttributeModification { Name = "userAccountControl", Operation = DirectoryAttributeOperation.Replace };
                modUac.Add(finalUac.ToString());
                conn.SendRequest(new ModifyRequest(targetDn, modUac));

                report.CreatedUsersWithRandomPassword++;
                message = "用户已创建，已生成随机初始密码并要求首次改密";
            }
            else
            {
                var modUac = new DirectoryAttributeModification { Name = "userAccountControl", Operation = DirectoryAttributeOperation.Replace };
                modUac.Add("514");
                conn.SendRequest(new ModifyRequest(targetDn, modUac));
                message = "用户已创建但保持禁用：未启用 LDAPS，无法安全设置初始密码";
            }
        }
        else if (objClass == "计算机")
        {
            var uacStr = BackupService.GetValue(obj, "userAccountControl");
            int uac = int.TryParse(uacStr, out var parsed) ? parsed : 4096;
            var modUac = new DirectoryAttributeModification { Name = "userAccountControl", Operation = DirectoryAttributeOperation.Replace };
            modUac.Add(uac.ToString());
            conn.SendRequest(new ModifyRequest(targetDn, modUac));
        }
    }

    private bool ReviveTombstone(
        LdapConnection conn,
        Dictionary<string, string> obj,
        BackupCompareItem target,
        RestoreOptions options,
        out string message,
        out bool skipped)
    {
        skipped = false;
        var tombDn = !string.IsNullOrWhiteSpace(target.TombstoneDn)
            ? target.TombstoneDn
            : BackupService.GetValue(obj, "__tombstoneDn");
        if (string.IsNullOrWhiteSpace(tombDn)) tombDn = BackupService.GetValue(obj, "__dn");
        if (string.IsNullOrWhiteSpace(tombDn)) throw new Exception("缺少墓碑 DN");

        var origDn = BackupService.GetValue(obj, "__origDn");
        var objClass = BackupService.InferObjectClass(obj);
        var name = BackupService.GetValue(obj, "__name");
        if (string.IsNullOrWhiteSpace(name)) name = BackupLdapHelper.RdnValue(origDn);

        var prefix = objClass == "OU" ? "OU" : "CN";
        var parent = "";
        if (!string.IsNullOrWhiteSpace(options.RestoreTargetOu)) parent = options.RestoreTargetOu;
        else if (!string.IsNullOrWhiteSpace(origDn))
        {
            var idx = origDn.IndexOf(',');
            if (idx >= 0) parent = origDn[(idx + 1)..];
        }

        if (string.IsNullOrWhiteSpace(parent)) throw new Exception("缺少墓碑复活的目标父容器");
        if (!BackupLdapHelper.Exists(conn, parent)) throw new Exception($"父容器不存在：{parent}");

        var rdn = $"{prefix}={name}";
        var newDn = $"{rdn},{parent}";
        if (BackupLdapHelper.Exists(conn, newDn))
        {
            if (options.ConflictPolicy == BackupConflictPolicy.Skip)
            {
                skipped = true;
                message = "目标 DN 已存在，跳过墓碑复活";
                return false;
            }
            if (options.ConflictPolicy == BackupConflictPolicy.Rename)
            {
                rdn = $"{prefix}={name}_Restored_{DateTime.Now:yyyyMMddHHmmss}";
                newDn = $"{rdn},{parent}";
            }
            else
            {
                throw new Exception("目标 DN 已被占用，无法复活");
            }
        }

        var restoreMod = new DirectoryAttributeModification
        {
            Name = "isDeleted",
            Operation = DirectoryAttributeOperation.Replace
        };
        restoreMod.Add("FALSE");
        conn.SendRequest(new ModifyRequest(tombDn, restoreMod));
        conn.SendRequest(new ModifyDNRequest(tombDn, parent, rdn) { DeleteOldRdn = true });

        var applyMsg = ApplyBusinessAttributes(conn, newDn, obj, new List<string>(), new RestoreOptions
        {
            ConflictPolicy = options.ConflictPolicy,
            RestoreOnlyDifferences = false,
            RestoreObjectLocation = false,
            Simulate = false,
            UseLdaps = options.UseLdaps,
            RestoreTargetOu = options.RestoreTargetOu
        });

        message = $"墓碑复活成功：{newDn}；{applyMsg}";
        return true;
    }

    private string ApplyBusinessAttributes(
        LdapConnection conn,
        string currentDn,
        Dictionary<string, string> obj,
        List<string> diffAttributes,
        RestoreOptions options)
    {
        var ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "objectGUID", "objectSid", "whenCreated", "whenChanged", "uSNCreated", "uSNChanged",
            "distinguishedName", "dSCorePropagationData", "instanceType", "replPropertyMetadata",
            "memberOf", "lastLogon", "lastLogOff", "lastLogonTimestamp", "pwdLastSet",
            "logonCount", "badPwdCount", "badPasswordTime", "ms-DS-SupportedEncryptionTypes",
            "objectClass", "canonicalName", "sAMAccountType", "primaryGroupID", "adminCount"
        };

        var keys = options.RestoreOnlyDifferences && diffAttributes != null && diffAttributes.Count > 0
            ? diffAttributes.Where(k => !k.Equals("位置移动", StringComparison.OrdinalIgnoreCase)
                                     && !k.Equals("member", StringComparison.OrdinalIgnoreCase))
                            .ToList()
            : obj.Keys.Where(k => !k.StartsWith("__") && !k.Equals("member", StringComparison.OrdinalIgnoreCase)
                                && !k.Equals("objectClass", StringComparison.OrdinalIgnoreCase)).ToList();

        var mods = new List<DirectoryAttributeModification>();
        foreach (var key in keys)
        {
            if (ignore.Contains(key)) continue;
            var val = BackupService.GetValue(obj, key);
            if (string.IsNullOrWhiteSpace(val)) continue;

            var mod = new DirectoryAttributeModification
            {
                Name = key,
                Operation = DirectoryAttributeOperation.Replace
            };
            if (BackupLdapHelper.IsMultiValued(key))
            {
                foreach (var v in val.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries))
                    mod.Add(v);
            }
            else
            {
                mod.Add(val);
            }
            if (mod.Count > 0) mods.Add(mod);
        }

        if (mods.Count > 0)
            conn.SendRequest(new ModifyRequest(currentDn, mods.ToArray()));

        var msg = "属性已恢复";
        if (options.RestoreObjectLocation && diffAttributes != null &&
            diffAttributes.Contains("位置移动", StringComparer.OrdinalIgnoreCase))
        {
            var originalDn = BackupService.GetValue(obj, "__dn");
            if (!string.IsNullOrWhiteSpace(originalDn) &&
                !originalDn.Equals(currentDn, StringComparison.OrdinalIgnoreCase))
            {
                var idx = originalDn.IndexOf(',');
                if (idx > 0)
                {
                    var parent = originalDn[(idx + 1)..];
                    var rdn = originalDn[..idx];
                    if (BackupLdapHelper.Exists(conn, parent) && !BackupLdapHelper.Exists(conn, originalDn))
                    {
                        try
                        {
                            conn.SendRequest(new ModifyDNRequest(currentDn, parent, rdn) { DeleteOldRdn = true });
                            msg += "；位置已还原";
                        }
                        catch
                        {
                            msg += "；位置还原失败";
                        }
                    }
                }
            }
        }
        return msg;
    }

    private void RestoreGroupMembers(
        LdapConnection conn,
        DomainSession session,
        Dictionary<string, string> obj,
        BackupCompareItem target)
    {
        var memberStr = BackupService.GetValue(obj, "member");
        if (string.IsNullOrWhiteSpace(memberStr)) return;

        var entry = BackupLdapHelper.FindEntry(conn, session.Profile.EffectiveBaseDn, obj, target.SourceDn);
        if (entry == null) return;
        var groupDn = entry.DistinguishedName;

        foreach (var memberDn in memberStr.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = memberDn.Trim();
            if (string.IsNullOrWhiteSpace(m)) continue;
            if (!BackupLdapHelper.Exists(conn, m)) continue;
            try
            {
                var mod = new DirectoryAttributeModification
                {
                    Name = "member",
                    Operation = DirectoryAttributeOperation.Add
                };
                mod.Add(m);
                conn.SendRequest(new ModifyRequest(groupDn, mod));
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "修改组成员失败");
            }
        }
    }
}

internal static class BackupLdapHelper
{
    private static readonly HashSet<string> IgnoreAttrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "objectguid", "objectsid", "whencreated", "whenchanged", "usncreated", "usnchanged",
        "distinguishedname", "dscorepropagationdata", "instancetype", "replpropertymetadata",
        "memberof", "lastlogon", "lastlogoff", "lastlogontimestamp", "pwdlastset",
        "logoncount", "badpwdcount", "badpasswordtime", "msds-supportedencryptiontypes",
        "objectclass", "canonicalname", "samaccounttype", "primarygroupid", "admincount"
    };

    private static readonly HashSet<string> MultiValued = new(StringComparer.OrdinalIgnoreCase)
    {
        "member", "servicePrincipalName", "proxyAddresses", "otherTelephone", "otherMailbox", "url"
    };

    public static bool IsMultiValued(string attr) => MultiValued.Contains(attr);

    public static string RdnValue(string dn)
    {
        if (string.IsNullOrWhiteSpace(dn)) return "";
        var first = dn.Split(',')[0];
        var idx = first.IndexOf('=');
        return idx >= 0 ? first[(idx + 1)..] : first;
    }

    public static bool Exists(LdapConnection conn, string dn)
    {
        try
        {
            var resp = (SearchResponse)conn.SendRequest(new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "1.1"));
            return resp.Entries.Count > 0;
        }
        catch { return false; }
    }

    public static SearchResultEntry? FindEntry(LdapConnection conn, string baseDn, Dictionary<string, string> obj, string originalDn)
    {
        var guid = BackupService.GetValue(obj, "objectGUID");
        if (string.IsNullOrWhiteSpace(guid)) guid = BackupService.GetValue(obj, "__guid");
        if (!string.IsNullOrWhiteSpace(guid))
        {
            if (Guid.TryParse(guid, out var g))
            {
                var e = TrySearch(conn, baseDn, $"(objectGUID={g})");
                if (e != null) return e;
            }
            else if (Guid.TryParseExact(guid, "N", out g))
            {
                var e = TrySearch(conn, baseDn, $"(objectGUID={g})");
                if (e != null) return e;
            }
        }

        var sam = BackupService.GetValue(obj, "sAMAccountName");
        if (string.IsNullOrWhiteSpace(sam)) sam = BackupService.GetValue(obj, "__sAMAccountName");
        if (!string.IsNullOrWhiteSpace(sam))
        {
            var e = TrySearch(conn, baseDn, $"(sAMAccountName={EscapeFilter(sam)})");
            if (e != null) return e;
        }

        if (!string.IsNullOrWhiteSpace(originalDn))
        {
            try
            {
                var resp = (SearchResponse)conn.SendRequest(new SearchRequest(originalDn, "(objectClass=*)", SearchScope.Base, "*"));
                if (resp.Entries.Count > 0) return resp.Entries[0];
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "按 DN 查找对象失败");
            }
        }

        var name = BackupService.GetValue(obj, "__name");
        if (string.IsNullOrWhiteSpace(name)) name = BackupService.GetValue(obj, "cn");
        if (!string.IsNullOrWhiteSpace(name))
        {
            var e = TrySearch(conn, baseDn, $"(cn={EscapeFilter(name)})");
            if (e != null) return e;
        }

        return null;
    }

    public static SearchResultEntry? FindTombstone(LdapConnection conn, string baseDn, Dictionary<string, string> obj)
    {
        var container = $"CN=Deleted Objects,{baseDn}";
        var guid = BackupService.GetValue(obj, "objectGUID");
        if (string.IsNullOrWhiteSpace(guid)) guid = BackupService.GetValue(obj, "__guid");
        var name = BackupService.GetValue(obj, "__name");

        string filter = "(isDeleted=TRUE)";
        if (!string.IsNullOrWhiteSpace(guid))
        {
            if (Guid.TryParse(guid, out var g)) filter = $"(&(isDeleted=TRUE)(objectGUID={g}))";
            else if (Guid.TryParseExact(guid, "N", out g)) filter = $"(&(isDeleted=TRUE)(objectGUID={g}))";
        }
        else if (!string.IsNullOrWhiteSpace(name))
        {
            filter = $"(&(isDeleted=TRUE)(name={EscapeFilter(name)}))";
        }

        try
        {
            var req = new SearchRequest(container, filter, SearchScope.Subtree,
                "distinguishedName", "name", "objectGUID", "whenChanged", "lastKnownParent", "objectClass");
            req.Controls.Add(new ShowDeletedControl());
            var resp = (SearchResponse)conn.SendRequest(req);
            return resp.Entries.Count > 0 ? resp.Entries[0] : null;
        }
        catch { return null; }
    }

    private static SearchResultEntry? TrySearch(LdapConnection conn, string baseDn, string filter)
    {
        try
        {
            var resp = (SearchResponse)conn.SendRequest(new SearchRequest(baseDn, filter, SearchScope.Subtree, "*"));
            return resp.Entries.Count > 0 ? resp.Entries[0] : null;
        }
        catch { return null; }
    }

        public static List<string> GetDifferenceAttributes(Dictionary<string, string> obj, SearchResultEntry entry, string backupDn)
    {
        var diffs = new List<string>();
        if (!entry.DistinguishedName.Equals(backupDn, StringComparison.OrdinalIgnoreCase))
            diffs.Add("位置移动");

        var backupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in obj)
        {
            if (kvp.Key.StartsWith("__")) continue;
            if (IgnoreAttrs.Contains(kvp.Key)) continue;
            backupKeys.Add(kvp.Key);
            if (kvp.Key.Equals("member", StringComparison.OrdinalIgnoreCase))
            {
                var backupMembers = NormalizeMember(kvp.Value);
                var adMembers = NormalizeMember(GetAdAttribute(entry, "member"));
                if (!string.Equals(backupMembers, adMembers, StringComparison.OrdinalIgnoreCase))
                    diffs.Add("member");
                continue;
            }
            var backupVal = kvp.Value ?? "";
            var adVal = GetAdAttribute(entry, kvp.Key);
            if (!string.Equals(backupVal, adVal, StringComparison.Ordinal))
                diffs.Add(kvp.Key);
        }

        foreach (string attrName in entry.Attributes.AttributeNames)
        {
            if (IgnoreAttrs.Contains(attrName)) continue;
            if (backupKeys.Contains(attrName)) continue;
            var adVal = GetAdAttribute(entry, attrName);
            if (!string.IsNullOrEmpty(adVal))
                diffs.Add(attrName);
        }

        return diffs;
    }

    private static string NormalizeMember(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var list = value.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
        return string.Join(" | ", list);
    }

        public static string GetAdAttribute(SearchResultEntry entry, string attr)
    {
        try
        {
            string? actual = null;
            foreach (string name in entry.Attributes.AttributeNames)
            {
                if (string.Equals(name, attr, StringComparison.OrdinalIgnoreCase)) { actual = name; break; }
            }
            if (actual == null) return "";
            var attrObj = entry.Attributes[actual];
            if (attrObj == null) return "";
            var vals = attrObj.GetValues(typeof(string)).Cast<string>().ToList();
            return string.Join(" | ", vals);
        }
        catch
        {
            try
            {
                string? actual = null;
                foreach (string name in entry.Attributes.AttributeNames)
                {
                    if (string.Equals(name, attr, StringComparison.OrdinalIgnoreCase)) { actual = name; break; }
                }
                if (actual == null) return "";
                var bytes = entry.Attributes[actual].GetValues(typeof(byte[]));
                if (bytes.Length > 0 && bytes[0] is byte[] b)
                    return BitConverter.ToString(b).Replace("-", "");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "读取 byte[] 属性失败");
            }
            return "";
        }
    }

    public static string EscapeFilter(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Replace("\\", "\\5c")
            .Replace("(", "\\28")
            .Replace(")", "\\29")
            .Replace("*", "\\2a")
            .Replace("\0", "\\00");
    }
}