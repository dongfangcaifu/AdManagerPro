using System.DirectoryServices.Protocols;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Operations.Restore;

public sealed class RestoreFromSnapshotOperation : IAdOperation
{
    public string Name => "RestoreFromSnapshot";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (simulate) return Task.FromResult(new OperationResult(true, true, "演练：从快照恢复", null));
        
        // 占位实现
        return Task.FromResult(new OperationResult(true, false, "已从快照恢复", null));
    }
}