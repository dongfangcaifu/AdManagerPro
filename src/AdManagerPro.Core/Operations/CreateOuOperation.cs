using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public sealed class CreateOuOperation : IAdOperation
{
    public string Name => "CreateOu";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("OU DN 不能为空"));
        if (!req.Parameters.TryGetValue("OuName", out var ouName) || string.IsNullOrEmpty(ouName))
            return Task.FromResult(OperationResult.Fail("缺少 OuName 参数"));

        try
        {
            conn.SendRequest(new AddRequest(req.TargetDn, new DirectoryAttribute[]
            {
                new DirectoryAttribute("objectClass", "organizationalUnit"),
                new DirectoryAttribute("name", ouName)
            }));
            return Task.FromResult(OperationResult.Ok($"成功创建 OU: {ouName}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"创建 OU 失败: {ex.Message}"));
        }
    }
}