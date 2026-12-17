using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Reports;

public sealed class GoogleReportSource : IReportSource
{
    public string SourceName => "Google Workspace";

    public Task<IReadOnlyList<Dictionary<string, string>>> QueryAsync(DomainProfile profile, ReportDefinition def, CancellationToken ct)
    {
        // 如果你需要真正接入 Google，请安装 Google.Apis.Admin.Reports.reports_v1 包并恢复之前的代码
        throw new NotImplementedException("Google Workspace 集成尚未配置 SDK。");
    }
}