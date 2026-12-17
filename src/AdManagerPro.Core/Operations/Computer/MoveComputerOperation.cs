using System.DirectoryServices.Protocols;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Operations.Computer;

public sealed class MoveComputerOperation : IAdOperation
{
    public string Name => "MoveComputer";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        var newOu = req.Parameters["NewOu"];
        if (simulate) return Task.FromResult(new OperationResult(true, true, $"演练：将移动计算机到 {newOu}", null));

        var cn = req.TargetDn.Split(',')[0];
        var modDn = new ModifyDNRequest(req.TargetDn, newOu, cn) { DeleteOldRdn = true };
        conn.SendRequest(modDn);

        return Task.FromResult(new OperationResult(true, false, $"已移动到 {newOu}", null));
    }
}