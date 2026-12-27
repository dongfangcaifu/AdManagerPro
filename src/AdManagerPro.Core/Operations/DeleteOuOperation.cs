using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public sealed class DeleteOuOperation : IAdOperation
{
    public string Name => "DeleteOu";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("OU DN 不能为空"));

        try
        {
            conn.SendRequest(new DeleteRequest(req.TargetDn));
            return Task.FromResult(OperationResult.Ok("已删除 OU"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"删除 OU 失败: {ex.Message}"));
        }
    }
}