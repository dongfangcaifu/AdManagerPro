using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations.Group;

public sealed class CreateGroupOperation : IAdOperation
{
    public string Name => "CreateGroup";

    public Task<OperationResult> ExecuteAsync(
        LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.TargetDn))
            return Task.FromResult(OperationResult.Fail("组 DN 不能为空"));
        if (!req.Parameters.TryGetValue("GroupName", out var groupName) || string.IsNullOrEmpty(groupName))
            return Task.FromResult(OperationResult.Fail("缺少 GroupName 参数"));

        try
        {
            conn.SendRequest(new AddRequest(req.TargetDn, new DirectoryAttribute[]
            {
                new DirectoryAttribute("objectClass", "group"),
                new DirectoryAttribute("cn", groupName),
                new DirectoryAttribute("sAMAccountName", groupName),
                new DirectoryAttribute("groupType", "-2147483646")
            }));
            return Task.FromResult(OperationResult.Ok($"成功创建组: {groupName}"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"创建组失败: {ex.Message}"));
        }
    }
}