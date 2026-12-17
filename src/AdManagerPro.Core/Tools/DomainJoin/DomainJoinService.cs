using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Tools.DomainJoin;

[Flags]
public enum JoinOptions : uint
{
    NETSETUP_JOIN_DOMAIN = 0x00000001,
    NETSETUP_ACCT_CREATE = 0x00000002,
    NETSETUP_ACCT_DELETE = 0x00000004,
    NETSETUP_DOMAIN_JOIN_IF_JOINED = 0x00000020,
    NETSETUP_JOIN_UNSECURE = 0x00000040,
    NETSETUP_MACHINE_PWD_PASSED = 0x00000080,
    NETSETUP_DEFER_SPN_SET = 0x10000000
}

public sealed class DomainJoinService
{
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint NetJoinDomain(
        string? lpServer,
        string lpDomain,
        string? lpMachineAccountOU,
        string? lpAccount,
        string? lpPassword,
        JoinOptions fJoinOptions);

    public async Task<(bool Success, string Message)> JoinAsync(
        DomainProfile profile, string adminUser, string adminPassword,
        string? machineAccountOu, CancellationToken ct)
    {
        var diag = new Diagnostics.ConnectivityDiagnostics();
        var steps = await diag.RunAsync(profile, adminUser, adminPassword, ct);
        
        var blocking = steps.FirstOrDefault(s =>
            s.Status == Diagnostics.DiagStatus.Fail &&
            (s.Name.Contains("DNS") || s.Name.Contains("TCP")));
        if (blocking != null)
            return (false, $"预检失败：{blocking.Name} — {blocking.Detail}");

        var netbios = profile.DomainDns.Split('.')[0].ToUpperInvariant();
        var lpDomain = profile.DomainDns;

        var options = JoinOptions.NETSETUP_JOIN_DOMAIN
                    | JoinOptions.NETSETUP_ACCT_CREATE
                    | JoinOptions.NETSETUP_DOMAIN_JOIN_IF_JOINED;

        var result = NetJoinDomain(
            null,
            lpDomain,
            string.IsNullOrWhiteSpace(machineAccountOu) ? null : machineAccountOu,
            adminUser,
            adminPassword,
            options);

        if (result == 0) 
            return (true, $"已成功加入域 {profile.DomainDns}");

        return (false, $"NetJoinDomain 返回 {result}（0x{result:X8}），请检查权限、OU 路径或网络连通性。");
    }
}