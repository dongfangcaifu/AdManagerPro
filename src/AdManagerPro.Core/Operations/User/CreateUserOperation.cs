using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

public class CreateUserOperation : IAdOperation
{
    public string Name => "CreateUser";

    public Task<OperationResult> ExecuteAsync(
        LdapConnection conn,
        OperationRequest request,
        bool simulate,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));

        if (!conn.SessionOptions.SecureSocketLayer)
            return Task.FromResult(OperationResult.Fail("新建用户必须在 LDAPS (636) 通道下进行，请启用 LDAPS 后重试"));

        if (!request.Parameters.TryGetValue("ParentOuDn", out var parentOuDn) || string.IsNullOrEmpty(parentOuDn))
            return Task.FromResult(OperationResult.Fail("缺少 ParentOuDn 参数"));
        if (!request.Parameters.TryGetValue("Sam", out var sam) || string.IsNullOrEmpty(sam))
            return Task.FromResult(OperationResult.Fail("缺少 Sam 参数"));
        if (!request.Parameters.TryGetValue("GivenName", out var givenName))
            return Task.FromResult(OperationResult.Fail("缺少 GivenName 参数"));
        if (!request.Parameters.TryGetValue("Sn", out var sn))
            return Task.FromResult(OperationResult.Fail("缺少 Sn 参数"));
        if (!request.Parameters.TryGetValue("Pwd", out var pwd) || string.IsNullOrEmpty(pwd))
            return Task.FromResult(OperationResult.Fail("缺少 Pwd 参数"));

        var mustChangePwd = request.Parameters.TryGetValue("MustChangePwd", out var mcp) && bool.TryParse(mcp, out var mcpBool) && mcpBool;
        var pwdNeverExpires = request.Parameters.TryGetValue("PwdNeverExpires", out var pne) && bool.TryParse(pne, out var pneBool) && pneBool;
        var cantChangePwd = request.Parameters.TryGetValue("CantChangePwd", out var ccp) && bool.TryParse(ccp, out var ccpBool) && ccpBool;

        request.Parameters.TryGetValue("Desc", out var desc);
        request.Parameters.TryGetValue("Mail", out var mail);
        request.Parameters.TryGetValue("EmpId", out var empId);
        request.Parameters.TryGetValue("DomainDns", out var domainDns);

        var cn = $"{givenName} {sn}".Trim();
        var targetDn = $"CN={cn},{parentOuDn}";

        try
        {
            var attrs = new List<DirectoryAttribute>
            {
                new DirectoryAttribute("objectClass", "user"),
                new DirectoryAttribute("sAMAccountName", sam),
                new DirectoryAttribute("givenName", givenName),
                new DirectoryAttribute("sn", sn),
                new DirectoryAttribute("displayName", cn),
                new DirectoryAttribute("userAccountControl", "514")
            };

            if (!string.IsNullOrWhiteSpace(domainDns))
                attrs.Add(new DirectoryAttribute("userPrincipalName", $"{sam}@{domainDns}"));

            if (!string.IsNullOrWhiteSpace(desc)) attrs.Add(new DirectoryAttribute("description", desc));
            if (!string.IsNullOrWhiteSpace(mail)) attrs.Add(new DirectoryAttribute("mail", mail));
            if (!string.IsNullOrWhiteSpace(empId)) attrs.Add(new DirectoryAttribute("employeeID", empId));

            conn.SendRequest(new AddRequest(targetDn, attrs.ToArray()));

            var modPwd = new DirectoryAttributeModification
            {
                Name = "unicodePwd",
                Operation = DirectoryAttributeOperation.Replace
            };
            modPwd.Add(Encoding.Unicode.GetBytes($"\"{pwd}\""));
            conn.SendRequest(new ModifyRequest(targetDn, modPwd));

            int finalUac = 512;
            if (pwdNeverExpires) finalUac |= 0x10000;
            if (cantChangePwd) finalUac |= 0x40;

            var mods = new List<DirectoryAttributeModification>
            {
                new DirectoryAttributeModification
                {
                    Name = "userAccountControl",
                    Operation = DirectoryAttributeOperation.Replace
                }
            };
            mods[0].Add(finalUac.ToString());

            if (mustChangePwd)
            {
                var modPwdLastSet = new DirectoryAttributeModification
                {
                    Name = "pwdLastSet",
                    Operation = DirectoryAttributeOperation.Replace
                };
                modPwdLastSet.Add("0");
                mods.Add(modPwdLastSet);
            }

            conn.SendRequest(new ModifyRequest(targetDn, mods.ToArray()));

            return Task.FromResult(OperationResult.Ok($"成功创建用户: {sam}"));
        }
        catch (DirectoryOperationException doe) when (doe.Response?.ResultCode == ResultCode.EntryAlreadyExists)
        {
            return Task.FromResult(OperationResult.Fail($"对象已存在: {targetDn}，请更换显示名或账号"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"创建用户失败: {ex.Message}"));
        }
    }
}