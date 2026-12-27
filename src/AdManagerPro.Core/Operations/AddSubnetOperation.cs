using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public sealed class AddSubnetOperation : IAdOperation
{
    public string Name => "AddSubnet";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("子网 DN 不能为空"));
        if (!req.Parameters.TryGetValue("SubnetName", out var subnetName) || string.IsNullOrEmpty(subnetName))
            return Task.FromResult(OperationResult.Fail("缺少 SubnetName 参数"));

        try
        {
            conn.SendRequest(new AddRequest(req.TargetDn, new DirectoryAttribute[]
            {
                new DirectoryAttribute("objectClass", "subnet"),
                new DirectoryAttribute("cn", subnetName)
            }));
            return Task.FromResult(OperationResult.Ok($"成功添加子网: {subnetName}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"添加子网失败: {ex.Message}"));
        }
    }
}