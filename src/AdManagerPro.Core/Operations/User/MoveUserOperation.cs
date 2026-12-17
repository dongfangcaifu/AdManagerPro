using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

public class MoveUserOperation : IAdOperation
{
    public string Name => "MoveUser";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));
        if (!request.Parameters.TryGetValue("TargetOu", out var targetOu) || string.IsNullOrEmpty(targetOu))
            return Task.FromResult(OperationResult.Fail("缺少 TargetOu 参数"));

        try
        {
            var rdn = request.TargetDn.Split(',')[0];
            conn.SendRequest(new ModifyDNRequest(request.TargetDn, targetOu, rdn) { DeleteOldRdn = true });
            return Task.FromResult(OperationResult.Ok($"已移动到 {targetOu}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"移动失败: {ex.Message}"));
        }
    }
}