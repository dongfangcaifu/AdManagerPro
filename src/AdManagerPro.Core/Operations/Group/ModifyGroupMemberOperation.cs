using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Operations.Group;

public sealed class ModifyGroupMemberOperation : IAdOperation
{
    public string Name => "ModifyGroupMember";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("组 DN 不能为空"));
        if (!req.Parameters.TryGetValue("Action", out var action) || string.IsNullOrEmpty(action))
            return Task.FromResult(OperationResult.Fail("缺少 Action 参数"));
        if (!req.Parameters.TryGetValue("MemberDn", out var memberDn) || string.IsNullOrEmpty(memberDn))
            return Task.FromResult(OperationResult.Fail("缺少 MemberDn 参数"));

        try
        {
            var attr = new DirectoryAttributeModification
            {
                Name = "member",
                Operation = string.Equals(action, "Add", StringComparison.OrdinalIgnoreCase)
                    ? DirectoryAttributeOperation.Add
                    : DirectoryAttributeOperation.Delete
            };
            attr.Add(memberDn);
            conn.SendRequest(new ModifyRequest(req.TargetDn, attr));
            return Task.FromResult(OperationResult.Ok($"已{action}成员: {memberDn}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"修改组成员失败: {ex.Message}"));
        }
    }
}