using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

/// <summary>
/// 从备份 JSON 恢复单个对象。Action 为 "Add" 或 "Modify"。
/// 参数：
///   - BackupJson: JsonSerializer.Serialize 后的 Dictionary&lt;string, JsonElement&gt;
///   - Action:     "Add" 或 "Modify"
/// 恢复时会过滤系统属性（objectGUID/objectSid 等），Add 分支同样过滤（原实现漏掉了，会导致 Add 失败）。
/// </summary>
public class RestoreBackupObjectOperation : IAdOperation
{
    public string Name => "RestoreBackupObject";

    private static readonly HashSet<string> IgnoreAttrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "objectSid", "objectGUID", "distinguishedName", "userAccountControl",
        "pwdLastSet", "lastLogonTimestamp", "whenCreated", "whenChanged",
        "usnCreated", "usnChanged", "memberOf", "member", "canonicalName"
    };

    public Task<OperationResult> ExecuteAsync(
        LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (!request.Parameters.TryGetValue("BackupJson", out var backupJson) || string.IsNullOrEmpty(backupJson))
            return Task.FromResult(OperationResult.Fail("缺少 BackupJson 参数"));
        if (!request.Parameters.TryGetValue("Action", out var action) || string.IsNullOrEmpty(action))
            return Task.FromResult(OperationResult.Fail("缺少 Action 参数"));

        Dictionary<string, JsonElement>? item;
        try
        {
            item = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(backupJson);
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"BackupJson 解析失败: {ex.Message}"));
        }
        if (item == null)
            return Task.FromResult(OperationResult.Fail("BackupJson 反序列化为 null"));

        if (!item.TryGetValue("__dn", out var dnElem))
            return Task.FromResult(OperationResult.Fail("BackupJson 缺少 __dn"));

        var dn = dnElem.ValueKind == JsonValueKind.Array
            ? dnElem.EnumerateArray().Select(e => e.GetString()).FirstOrDefault(s => s != null) ?? ""
            : dnElem.GetString() ?? "";
        if (string.IsNullOrEmpty(dn))
            return Task.FromResult(OperationResult.Fail("__dn 为空"));

        try
        {
            if (string.Equals(action, "Add", StringComparison.OrdinalIgnoreCase))
            {
                var attributes = new List<DirectoryAttribute>();
                foreach (var kvp in item)
                {
                    if (kvp.Key.StartsWith("__")) continue;
                    if (IgnoreAttrs.Contains(kvp.Key)) continue;
                    if (kvp.Value.ValueKind != JsonValueKind.Array) continue;

                    var attr = new DirectoryAttribute(kvp.Key);
                    foreach (var val in kvp.Value.EnumerateArray())
                    {
                        var str = val.GetString();
                        if (str != null) attr.Add(str);
                    }
                    if (attr.Count > 0) attributes.Add(attr);
                }

                if (!attributes.Any(a => a.Name.Equals("objectClass", StringComparison.OrdinalIgnoreCase)))
                {
                    var ocStr = GetJsonString(item, "objectClass");
                    attributes.Add(new DirectoryAttribute("objectClass",
                        string.IsNullOrEmpty(ocStr) ? "user" : ocStr.Split('|')[0].Trim()));
                }

                conn.SendRequest(new AddRequest(dn, attributes.ToArray()));
                return Task.FromResult(OperationResult.Ok($"已新增对象 {dn}"));
            }
            else if (string.Equals(action, "Modify", StringComparison.OrdinalIgnoreCase))
            {
                var mods = new List<DirectoryAttributeModification>();
                foreach (var kvp in item)
                {
                    if (kvp.Key.StartsWith("__")) continue;
                    if (IgnoreAttrs.Contains(kvp.Key)) continue;
                    if (kvp.Value.ValueKind != JsonValueKind.Array) continue;

                    var mod = new DirectoryAttributeModification
                    {
                        Name = kvp.Key,
                        Operation = DirectoryAttributeOperation.Replace
                    };
                    bool hasVal = false;
                    foreach (var val in kvp.Value.EnumerateArray())
                    {
                        var str = val.GetString();
                        if (str != null) { mod.Add(str); hasVal = true; }
                    }
                    if (hasVal) mods.Add(mod);
                }

                if (mods.Count > 0)
                    conn.SendRequest(new ModifyRequest(dn, mods.ToArray()));
                return Task.FromResult(OperationResult.Ok($"已更新对象 {dn}"));
            }
            else
            {
                return Task.FromResult(OperationResult.Fail($"未知 Action: {action}"));
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"恢复失败: {ex.Message}"));
        }
    }

    private static string GetJsonString(Dictionary<string, JsonElement> item, string key)
    {
        var kvp = item.FirstOrDefault(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (kvp.Key == null) return "";
        if (kvp.Value.ValueKind == JsonValueKind.Array)
            return string.Join(" | ", kvp.Value.EnumerateArray().Select(e => e.GetString()).Where(s => s != null));
        return kvp.Value.ToString();
    }
}