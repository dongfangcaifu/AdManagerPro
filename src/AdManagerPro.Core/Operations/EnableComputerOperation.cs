using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public sealed class EnableComputerOperation : IAdOperation
{
    public string Name => "EnableComputer";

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
                return OperationResult.Fail("未找到计算机");

            var uacStr = search.Entries[0].Attributes["userAccountControl"]?[0]?.ToString() ?? "4096";
            int uac = int.Parse(uacStr);
            if ((uac & 0x2) == 0)
                return OperationResult.Ok("计算机已处于启用状态");

            uac &= ~0x2;
            var mod = new DirectoryAttributeModification
            {
                Name = "userAccountControl",
                Operation = DirectoryAttributeOperation.Replace
            };
            mod.Add(uac.ToString());
            conn.SendRequest(new ModifyRequest(request.TargetDn, mod));
            return OperationResult.Ok("已启用计算机");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"启用计算机失败: {ex.Message}");
        }
    }
}