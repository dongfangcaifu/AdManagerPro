using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Automation;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Reports;
using AdManagerPro.Core.Tools.PasswordExpiry;
using Quartz;

namespace AdManagerPro.Service.Jobs;

/// <summary>
/// 执行所有启用的自动化任务。
/// 关键约束：
///  1. 每个任务独立 try/catch，单任务失败不影响其它任务；
///  2. 走 OperationOrchestrator，禁止在 Job 里直接发 LDAP 写请求；
///  3. 按 AutomationTask.CronExpression 判断到期；
///  4. 演练/审批状态通过参数显式传入，不修改 Orchestrator 实例状态。
/// </summary>
[DisallowConcurrentExecution]
public sealed class AutomationJob : IJob
{
    private readonly AutomationTaskStore _store;
    private readonly ProfileStore _profiles;
    private readonly OperationOrchestrator _orchestrator;
    private readonly DomainSessionManager _sessions;

    public AutomationJob(
        AutomationTaskStore store,
        ProfileStore profiles,
        OperationOrchestrator orchestrator,
        DomainSessionManager sessions)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context?.CancellationToken ?? CancellationToken.None;

        List<AutomationTask> tasks;
        try
        {
            tasks = _store.LoadEnabled();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "读取自动化任务列表失败，本轮跳过");
            return;
        }

        var now = DateTimeOffset.Now;

        foreach (var task in tasks)
        {
            try
            {
                if (!IsDue(task, now))
                    continue;

                await ExecuteOne(task, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Serilog.Log.Warning("自动化任务被取消 task={Task}", task.Name);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "自动化任务执行异常 task={Task} op={Op}", task.Name, task.OperationName);
            }
        }
    }

    private static bool IsDue(AutomationTask task, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(task.CronExpression))
            return false;

        try
        {
            var cron = new CronExpression(task.CronExpression);
            var windowStart = now.AddMinutes(-1);
            var next = cron.GetNextValidTimeAfter(windowStart);
            return next.HasValue && next.Value <= now;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "无效 CronExpression task={Task} cron={Cron}", task.Name, task.CronExpression);
            return false;
        }
    }

    private async Task ExecuteOne(AutomationTask task, CancellationToken ct)
    {
        if (task == null) return;

        var profile = FindProfile(task.DomainProfileId);
        if (profile == null)
        {
            Serilog.Log.Error(
                "自动化任务缺少域配置 task={Task} profileId={ProfileId}",
                task.Name, task.DomainProfileId);
            return;
        }

        var parameters = task.Parameters != null
            ? new Dictionary<string, string>(task.Parameters)
            : new Dictionary<string, string>();

        var operationName = task.OperationName;
        var targetDn = parameters.TryGetValue("TargetDn", out var dn) ? dn : string.Empty;

        if (string.Equals(operationName, "PasswordExpiryMail", StringComparison.OrdinalIgnoreCase))
        {
            var days = 7;
            if (parameters.TryGetValue("Days", out var daysStr) &&
                int.TryParse(daysStr, out var parsedDays) &&
                parsedDays > 0)
            {
                days = parsedDays;
            }

            var expiring = await new PasswordExpiryService(_sessions)
                .QueryExpiringAsync(profile, days, ct)
                .ConfigureAwait(false);

            var columns = new List<ReportColumn>
            {
                new ReportColumn("SamAccountName", "账号", ""),
                new ReportColumn("DisplayName", "显示名", ""),
                new ReportColumn("StatusText", "状态", "")
            };

            var rows = expiring.Select(x => new Dictionary<string, string>
            {
                ["SamAccountName"] = x.SamAccountName ?? "",
                ["DisplayName"] = x.DisplayName ?? "",
                ["StatusText"] = x.StatusText ?? ""
            }).ToList();

            parameters["ColumnsJson"] = System.Text.Json.JsonSerializer.Serialize(columns);
            parameters["ReportRowsJson"] = System.Text.Json.JsonSerializer.Serialize(rows);

            if (!parameters.ContainsKey("HtmlBody"))
            {
                parameters["HtmlBody"] = string.Join("<br>",
                    expiring.Select(x => $"{x.SamAccountName}: {x.StatusText}"));
            }

            if (!parameters.ContainsKey("AttachmentName"))
                parameters["AttachmentName"] = "PasswordExpiry.xlsx";

            operationName = "ReportMail";
            targetDn = "mail";
        }

        var req = new OperationRequest(
            task.DomainProfileId,
            operationName,
            targetDn,
            parameters);

        var requireApproval = task.ApprovalPolicy == ApprovalPolicy.Required;

        var result = await _orchestrator
            .ExecuteAsync(profile, req, task.Simulate, requireApproval, ct)
            .ConfigureAwait(false);

        if (result.Success)
        {
            Serilog.Log.Information(
                "自动化任务完成 task={Task} op={Op} simulated={Simulated} dc={Dc} msg={Message}",
                task.Name, operationName, result.Simulated, result.ActualDc, result.Message);
        }
        else
        {
            Serilog.Log.Warning(
                "自动化任务失败 task={Task} op={Op} msg={Message}",
                task.Name, operationName, result.Message);
        }
    }

    private DomainProfile? FindProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return null;

        foreach (var p in _profiles.LoadAll())
        {
            if (string.Equals(p.Id, profileId, StringComparison.Ordinal))
                return p;
        }
        return null;
    }
}