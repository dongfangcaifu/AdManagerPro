using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

/// <summary>
/// 批量导入（Excel 驱动）新建用户。
/// 与 CreateUserOperation 的差异：不需要 sn/givenName，只处理 displayName + sam。
/// 建用户时先 514（禁用），设密码后再 512（启用），避免中间时间窗口用户无密码。
/// </summary>
public class ImportUserOperation : IAdOperation
{
    public string Name => "ImportUser";

    public Task<OperationResult> ExecuteAsync(
        LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));
        if (!conn.SessionOptions.SecureSocketLayer)
            return Task.FromResult(OperationResult.Fail("新建用户必须在 LDAPS (636) 通道下进行"));

        if (!request.Parameters.TryGetValue("Sam", out var sam) || string.IsNullOrEmpty(sam))
            return Task.FromResult(OperationResult.Fail("缺少 Sam 参数"));
        if (!request.Parameters.TryGetValue("DisplayName", out var displayName) || string.IsNullOrEmpty(displayName))
            return Task.FromResult(OperationResult.Fail("缺少 DisplayName 参数"));
        if (!request.Parameters.TryGetValue("Pwd", out var pwd) || string.IsNullOrEmpty(pwd))
            return Task.FromResult(OperationResult.Fail("缺少 Pwd 参数"));
        request.Parameters.TryGetValue("DomainDns", out var domainDns);

        try
        {
            // 1) 建用户（514 = 禁用）
            var attrs = new List<DirectoryAttribute>
            {
                new DirectoryAttribute("objectClass", "user"),
                new DirectoryAttribute("sAMAccountName", sam),
                new DirectoryAttribute("displayName", displayName),
                new DirectoryAttribute("userAccountControl", "514")
            };
            if (!string.IsNullOrWhiteSpace(domainDns))
                attrs.Add(new DirectoryAttribute("userPrincipalName", $"{sam}@{domainDns}"));

            conn.SendRequest(new AddRequest(request.TargetDn, attrs.ToArray()));

            // 2) 设密码（unicodePwd 必须在 LDAPS 下）
            var modPwd = new DirectoryAttributeModification
            {
                Name = "unicodePwd",
                Operation = DirectoryAttributeOperation.Replace
            };
            modPwd.Add(Encoding.Unicode.GetBytes($"\"{pwd}\""));
            conn.SendRequest(new ModifyRequest(request.TargetDn, modPwd));

            // 3) 启用用户（512）+ 要求下次改密（pwdLastSet=0）
            var mods = new List<DirectoryAttributeModification>
            {
                new DirectoryAttributeModification
                {
                    Name = "userAccountControl",
                    Operation = DirectoryAttributeOperation.Replace
                },
                new DirectoryAttributeModification
                {
                    Name = "pwdLastSet",
                    Operation = DirectoryAttributeOperation.Replace
                }
            };
            mods[0].Add("512");
            mods[1].Add("0");
            conn.SendRequest(new ModifyRequest(request.TargetDn, mods.ToArray()));

            return Task.FromResult(OperationResult.Ok($"成功导入用户: {sam}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"导入用户失败: {ex.Message}"));
        }
    }
}