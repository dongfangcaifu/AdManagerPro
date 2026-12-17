using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Tools.StaleObjects;

public sealed class StaleCleanupOperation : IAdOperation
{
    public string Name => "StaleCleanup";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req,
        bool simulate, CancellationToken ct)
    {
        var targetDn = req.TargetDn;
        var quarantineOu = req.Parameters.TryGetValue("QuarantineOu", out var ou) ? ou : "";

        if (simulate)
            return Task.FromResult(new OperationResult(true, true,
                $"演练：将禁用 {targetDn} 并移入 {quarantineOu}", null));

        var disable = new DirectoryAttributeModification
        {
            Name = "userAccountControl",
            Operation = DirectoryAttributeOperation.Replace
        };
        disable.Add("514");
        conn.SendRequest(new ModifyRequest(targetDn, disable));

        if (!string.IsNullOrWhiteSpace(quarantineOu))
        {
            var cn = targetDn.Split(',')[0];
            var modDn = new ModifyDNRequest(targetDn, quarantineOu, cn)
            {
                DeleteOldRdn = true
            };
            conn.SendRequest(modDn);
        }

        return Task.FromResult(new OperationResult(true, false,
            $"已禁用并移入隔离 OU：{targetDn}", null));
    }
}