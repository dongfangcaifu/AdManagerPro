using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Operations.User;

public sealed class UnlockUserOperation : IAdOperation
{
    public string Name => "UnlockUser";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (simulate)
            return Task.FromResult(new OperationResult(true, true, $"【演练】将解锁用户 {req.TargetDn}", null));

        var mod = new DirectoryAttributeModification { Name = "lockoutTime", Operation = DirectoryAttributeOperation.Replace };
        mod.Add("0");
        conn.SendRequest(new ModifyRequest(req.TargetDn, mod));
        
        return Task.FromResult(new OperationResult(true, false, $"已成功解锁用户", null));
    }
}