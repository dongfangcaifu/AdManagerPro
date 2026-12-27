using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public sealed class MoveComputerOperation : IAdOperation
{
    public string Name => "MoveComputer";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("计算机 DN 不能为空"));
        if (!req.Parameters.TryGetValue("TargetOu", out var targetOu) || string.IsNullOrEmpty(targetOu))
            return Task.FromResult(OperationResult.Fail("缺少 TargetOu 参数"));

        try
        {
            var rdn = req.TargetDn.Split(',')[0];
            conn.SendRequest(new ModifyDNRequest(req.TargetDn, targetOu, rdn) { DeleteOldRdn = true });
            return Task.FromResult(OperationResult.Ok($"已移动到 {targetOu}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"移动计算机失败: {ex.Message}"));
        }
    }
}