using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public sealed class CleanupInactiveComputerOperation : IAdOperation
{
    public string Name => "CleanupInactiveComputer";

    public Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("计算机 DN 不能为空"));
        if (!req.Parameters.TryGetValue("QuarantineOu", out var quarantineOu) || string.IsNullOrEmpty(quarantineOu))
            return Task.FromResult(OperationResult.Fail("缺少 QuarantineOu 参数"));

        try
        {
            var searchReq = new SearchRequest(req.TargetDn, "(objectClass=*)", SearchScope.Base, "userAccountControl");
            var searchResp = (SearchResponse)conn.SendRequest(searchReq);
            if (searchResp.Entries.Count == 0)
                return Task.FromResult(OperationResult.Fail("未找到计算机对象"));

            var uacStr = searchResp.Entries[0].Attributes["userAccountControl"]?[0]?.ToString() ?? "4096";
            int uac = int.Parse(uacStr);

            if ((uac & 0x2) == 0)
            {
                uac |= 0x2;
                var mod = new DirectoryAttributeModification
                {
                    Name = "userAccountControl",
                    Operation = DirectoryAttributeOperation.Replace
                };
                mod.Add(uac.ToString());
                conn.SendRequest(new ModifyRequest(req.TargetDn, mod));
            }

            var rdn = req.TargetDn.Split(',')[0];
            conn.SendRequest(new ModifyDNRequest(req.TargetDn, quarantineOu, rdn) { DeleteOldRdn = true });

            return Task.FromResult(OperationResult.Ok($"已禁用并移入隔离 OU: {quarantineOu}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"清理计算机失败: {ex.Message}"));
        }
    }
}