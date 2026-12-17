using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

/// <summary>
/// 通用多属性更新。参数用 "Attr.<ldapAttrName>" 前缀传递，例如 Attr.department=Sales。
/// 值为空字符串时执行 Delete（删除该属性），非空则 Replace。
/// </summary>
public class UpdateUserAttributesOperation : IAdOperation
{
    public string Name => "UpdateUserAttributes";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));

        var mods = new List<DirectoryAttributeModification>();
        foreach (var kvp in request.Parameters)
        {
            if (!kvp.Key.StartsWith("Attr.")) continue;
            var attrName = kvp.Key.Substring("Attr.".Length);
            if (string.IsNullOrEmpty(attrName)) continue;

            var mod = new DirectoryAttributeModification { Name = attrName, Operation = DirectoryAttributeOperation.Replace };
            if (!string.IsNullOrEmpty(kvp.Value))
                mod.Add(kvp.Value);
            else
                mod.Operation = DirectoryAttributeOperation.Delete;
            mods.Add(mod);
        }

        if (mods.Count == 0)
            return Task.FromResult(OperationResult.Ok("无属性变更"));

        try
        {
            conn.SendRequest(new ModifyRequest(request.TargetDn, mods.ToArray()));
            return Task.FromResult(OperationResult.Ok($"已更新 {mods.Count} 个属性"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"更新属性失败: {ex.Message}"));
        }
    }
}