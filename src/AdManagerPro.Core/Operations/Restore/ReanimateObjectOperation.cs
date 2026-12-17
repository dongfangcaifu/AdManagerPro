using System.DirectoryServices.Protocols;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Operations.Restore;

public sealed class ReanimateObjectOperation : IAdOperation
{
    public string Name => "ReanimateObject";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        var targetDn = req.Parameters["NewDn"];
        if (simulate) return Task.FromResult(new OperationResult(true, true, $"演练：将复活对象到 {targetDn}", null));

        var modIsDeleted = new DirectoryAttributeModification { Name = "isDeleted", Operation = DirectoryAttributeOperation.Delete };
        var modDn = new DirectoryAttributeModification { Name = "distinguishedName", Operation = DirectoryAttributeOperation.Replace };
        modDn.Add(targetDn);

        conn.SendRequest(new ModifyRequest(req.TargetDn, modIsDeleted, modDn));
        return Task.FromResult(new OperationResult(true, false, $"已复活到 {targetDn}", null));
    }
}