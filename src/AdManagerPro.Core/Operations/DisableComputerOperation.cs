using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public sealed class DisableComputerOperation : IAdOperation
{
    public string Name => "DisableComputer";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("目标 DN 不能为空"));

        try
        {
            var searchReq = new SearchRequest(req.TargetDn, "(objectClass=*)", SearchScope.Base, "userAccountControl");
            var searchResp = (SearchResponse)conn.SendRequest(searchReq);
            if (searchResp.Entries.Count == 0)
                return Task.FromResult(OperationResult.Fail("未找到计算机对象"));

            var uacStr = searchResp.Entries[0].Attributes["userAccountControl"]?[0]?.ToString() ?? "4096";
            int uac = int.Parse(uacStr);

            if ((uac & 0x2) != 0)
                return Task.FromResult(OperationResult.Ok("计算机已处于禁用状态"));

            uac |= 0x2;
            var mod = new DirectoryAttributeModification
            {
                Name = "userAccountControl",
                Operation = DirectoryAttributeOperation.Replace
            };
            mod.Add(uac.ToString());
            conn.SendRequest(new ModifyRequest(req.TargetDn, mod));
            return Task.FromResult(OperationResult.Ok("已禁用计算机"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"禁用计算机失败: {ex.Message}"));
        }
    }
}