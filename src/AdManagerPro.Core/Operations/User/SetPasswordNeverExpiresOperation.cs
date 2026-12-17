using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.User;

public class SetPasswordNeverExpiresOperation : IAdOperation
{
    public string Name => "SetPasswordNeverExpires";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest request, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));

        try
        {
            var resp = (SearchResponse)conn.SendRequest(new SearchRequest(request.TargetDn, "(objectClass=*)", SearchScope.Base, "userAccountControl"));
            if (resp.Entries.Count == 0)
                return Task.FromResult(OperationResult.Fail("未找到目标对象"));
            int uac = int.Parse(resp.Entries[0].Attributes["userAccountControl"]?[0]?.ToString() ?? "512") | 65536;
            var mod = new DirectoryAttributeModification { Name = "userAccountControl", Operation = DirectoryAttributeOperation.Replace };
            mod.Add(uac.ToString());
            conn.SendRequest(new ModifyRequest(request.TargetDn, mod));
            return Task.FromResult(OperationResult.Ok("已设置密码永不过期"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"设置密码永不过期失败: {ex.Message}"));
        }
    }
}