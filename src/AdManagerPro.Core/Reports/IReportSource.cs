using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Reports;

public sealed record ReportColumn(string Key, string DisplayName, string Attribute);

public sealed record ReportDefinition(
    string Name,
    string ObjectFilter,
    IReadOnlyList<ReportColumn> Columns,
    string? LdapFilterSuffix = null);

public interface IReportSource
{
    string SourceName { get; }
    // 【修改】统一使用 DomainProfile
    Task<IReadOnlyList<Dictionary<string, string>>> QueryAsync(
        DomainProfile profile, ReportDefinition def, CancellationToken ct);
}