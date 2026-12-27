using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Operations.User;

public sealed class EnableUserOperation : IAdOperation
{
    public string Name => "EnableUser";

    public async Task<OperationResult> ExecuteAsync(
        LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return OperationResult.Fail("目标 DN 不能为空");

        try
        {
            var search = (SearchResponse)conn.SendRequest(
                new SearchRequest(request.TargetDn, "(objectClass=*)", SearchScope.Base, "userAccountControl"));
            if (search.Entries.Count == 0)
                return OperationResult.Fail("未找到用户");

            var uacStr = search.Entries[0].Attributes["userAccountControl"]?[0]?.ToString() ?? "512";
            int uac = int.Parse(uacStr);
            if ((uac & 0x2) == 0)
                return OperationResult.Ok("用户已处于启用状态");

            uac &= ~0x2;
            var mod = new DirectoryAttributeModification
            {
                Name = "userAccountControl",
                Operation = DirectoryAttributeOperation.Replace
            };
            mod.Add(uac.ToString());
            conn.SendRequest(new ModifyRequest(request.TargetDn, mod));
            return OperationResult.Ok("已启用用户");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"启用用户失败: {ex.Message}");
        }
    }
}