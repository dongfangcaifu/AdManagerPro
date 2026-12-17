using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

public class RestoreObjectOperation : IAdOperation
{
    public string Name => "RestoreObject";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));
        if (!request.Parameters.TryGetValue("RestoreTargetOu", out var restoreOu) || string.IsNullOrEmpty(restoreOu))
            return Task.FromResult(OperationResult.Fail("缺少 RestoreTargetOu 参数"));
        if (!request.Parameters.TryGetValue("LeafCn", out var leafCn) || string.IsNullOrEmpty(leafCn))
            return Task.FromResult(OperationResult.Fail("缺少 LeafCn 参数"));

        try
        {
            var restoreMod = new DirectoryAttributeModification { Name = "isDeleted", Operation = DirectoryAttributeOperation.Replace };
            restoreMod.Add("FALSE");
            conn.SendRequest(new ModifyRequest(request.TargetDn, restoreMod));
            conn.SendRequest(new ModifyDNRequest(request.TargetDn, restoreOu, leafCn) { DeleteOldRdn = true });
            return Task.FromResult(OperationResult.Ok($"已恢复到 {leafCn},{restoreOu}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"恢复失败: {ex.Message}"));
        }
    }
}