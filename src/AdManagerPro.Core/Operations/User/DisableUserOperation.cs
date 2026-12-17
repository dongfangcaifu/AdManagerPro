using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Operations.User;

public sealed class DisableUserOperation : IAdOperation
{
    public string Name => "DisableUser";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (simulate)
            return Task.FromResult(new OperationResult(true, true, $"【演练】将禁用用户 {req.TargetDn}", null));

        var mod = new DirectoryAttributeModification { Name = "userAccountControl", Operation = DirectoryAttributeOperation.Replace };
        mod.Add("514"); // 0x202 = 禁用
        conn.SendRequest(new ModifyRequest(req.TargetDn, mod));
        
        return Task.FromResult(new OperationResult(true, false, $"已成功禁用用户", null));
    }
}