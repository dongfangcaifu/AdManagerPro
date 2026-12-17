using System;
using System.DirectoryServices.Protocols;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Operations.User;

/// <summary>
/// 重置用户密码。必须在 LDAPS 通道下执行（AD 强制要求 unicodePwd 走加密）。
/// 重置后 pwdLastSet=0，要求用户下次登录修改密码。
/// 注：simulate 参数由 OperationOrchestrator 提前拦截，执行到这里时 simulate 必为 false，
/// 保留参数仅为满足 IAdOperation 接口签名。
/// </summary>
public class ResetPasswordOperation : IAdOperation
{
    public string Name => "ResetPassword";

    public async Task<OperationResult> ExecuteAsync(
        LdapConnection conn,
        OperationRequest request,
        bool simulate,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return OperationResult.Fail("目标 DN 不能为空");

        // AD 强制要求 unicodePwd 修改必须走 LDAPS。
        // 直接检查连接实际状态，比依赖 ViewModel 的 UseLdaps 属性更可靠。
        if (!conn.SessionOptions.SecureSocketLayer)
            return OperationResult.Fail("密码修改必须在 LDAPS (636) 通道下进行，请启用 LDAPS 后重试");

        if (!request.Parameters.TryGetValue("NewPassword", out var newPwd) || string.IsNullOrEmpty(newPwd))
            return OperationResult.Fail("缺少 NewPassword 参数");

        try
        {
            // unicodePwd 必须用 UTF-16LE 并加双引号
            var modPwd = new DirectoryAttributeModification
            {
                Name = "unicodePwd",
                Operation = DirectoryAttributeOperation.Replace
            };
            modPwd.Add(Encoding.Unicode.GetBytes($"\"{newPwd}\""));
            conn.SendRequest(new ModifyRequest(request.TargetDn, modPwd));

            // pwdLastSet=0 要求下次登录修改密码
            var modPwdLastSet = new DirectoryAttributeModification
            {
                Name = "pwdLastSet",
                Operation = DirectoryAttributeOperation.Replace
            };
            modPwdLastSet.Add("0");
            conn.SendRequest(new ModifyRequest(request.TargetDn, modPwdLastSet));

            return OperationResult.Ok("密码已重置，并要求下次登录修改");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"重置密码失败: {ex.Message}");
        }
    }
}