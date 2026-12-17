using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

public class ForcePasswordChangeOperation : IAdOperation
{
    public string Name => "ForcePasswordChange";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));

        try
        {
            var mod = new DirectoryAttributeModification { Name = "pwdLastSet", Operation = DirectoryAttributeOperation.Replace };
            mod.Add("0");
            conn.SendRequest(new ModifyRequest(request.TargetDn, mod));
            return Task.FromResult(OperationResult.Ok("已强制下次登录修改密码"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"强制改密失败: {ex.Message}"));
        }
    }
}