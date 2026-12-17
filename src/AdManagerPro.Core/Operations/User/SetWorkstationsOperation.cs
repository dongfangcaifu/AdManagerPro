using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

public class SetWorkstationsOperation : IAdOperation
{
    public string Name => "SetWorkstations";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));
        if (!request.Parameters.TryGetValue("Workstations", out var workstations))
            return Task.FromResult(OperationResult.Fail("缺少 Workstations 参数"));

        try
        {
            if (string.IsNullOrWhiteSpace(workstations))
            {
                conn.SendRequest(new ModifyRequest(request.TargetDn, new DirectoryAttributeModification { Name = "userWorkstations", Operation = DirectoryAttributeOperation.Delete }));
                return Task.FromResult(OperationResult.Ok("已清除登录主机限制"));
            }
            else
            {
                var mod = new DirectoryAttributeModification { Name = "userWorkstations", Operation = DirectoryAttributeOperation.Replace };
                mod.Add(workstations);
                conn.SendRequest(new ModifyRequest(request.TargetDn, mod));
                return Task.FromResult(OperationResult.Ok($"已限制登录主机: {workstations}"));
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"应用登录限制失败: {ex.Message}"));
        }
    }
}