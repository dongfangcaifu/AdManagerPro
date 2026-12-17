using System.DirectoryServices.Protocols;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Operations.Group;

public sealed class ModifyGroupMemberOperation : IAdOperation
{
    public string Name => "ModifyGroupMember";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        var action = req.Parameters["Action"]; // Add or Remove
        var memberDn = req.Parameters["MemberDn"];

        if (simulate) return Task.FromResult(new OperationResult(true, true, $"演练：{action} 成员", null));

        var attr = new DirectoryAttributeModification
        {
            Name = "member",
            Operation = action == "Add" ? DirectoryAttributeOperation.Add : DirectoryAttributeOperation.Delete
        };
        attr.Add(memberDn);
        conn.SendRequest(new ModifyRequest(req.TargetDn, attr));

        return Task.FromResult(new OperationResult(true, false, $"已{action}成员", null));
    }
}