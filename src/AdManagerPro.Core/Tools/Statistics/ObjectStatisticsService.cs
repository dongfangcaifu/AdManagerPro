using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Reports;

namespace AdManagerPro.Core.Tools.Statistics;

public sealed class ObjectStatisticsService
{
    private readonly AdReportSource _adSource;

    public ObjectStatisticsService(AdReportSource adSource) => _adSource = adSource;

    public Task<IReadOnlyList<Dictionary<string, string>>> UserDetailAsync(
        DomainProfile profile, string? filterSuffix, CancellationToken ct)
    {
        var def = new ReportDefinition(
            "用户明细",
            "(objectClass=user)",
            new[]
            {
                new ReportColumn("sam", "登录名", "sAMAccountName"),
                new ReportColumn("display", "显示名", "displayName"),
                new ReportColumn("mail", "邮箱", "mail"),
                new ReportColumn("lastLogon", "最后登录", "lastLogonTimestamp"),
                new ReportColumn("pwdLastSet", "密码最后设置", "pwdLastSet"),
                new ReportColumn("ou", "OU", "distinguishedName")
            },
            filterSuffix);
        return _adSource.QueryAsync(profile, def, ct);
    }

    public Task<IReadOnlyList<Dictionary<string, string>>> ComputerDetailAsync(
        DomainProfile profile, string? filterSuffix, CancellationToken ct)
    {
        var def = new ReportDefinition(
            "计算机明细",
            "(objectClass=computer)",
            new[]
            {
                new ReportColumn("name", "计算机名", "name"),
                new ReportColumn("os", "操作系统", "operatingSystem"),
                new ReportColumn("lastLogon", "最后登录", "lastLogonTimestamp"),
                new ReportColumn("pwdLastSet", "密码最后设置", "pwdLastSet"),
                new ReportColumn("ou", "OU", "distinguishedName")
            },
            filterSuffix);
        return _adSource.QueryAsync(profile, def, ct);
    }
}