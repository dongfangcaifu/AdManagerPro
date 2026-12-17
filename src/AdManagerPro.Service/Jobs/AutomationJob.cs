using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Automation;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Operations;
using Quartz;

namespace AdManagerPro.Service.Jobs;

/// <summary>
/// 执行所有启用的自动化任务。
/// 关键约束：
///  1. 每个任务独立 try/catch，单任务失败不影响其它任务；
///  2. 走 OperationOrchestrator，禁止在 Job 里直接发 LDAP 请求（丢审计）；
///  3. 演练/审批状态通过参数显式传入，不修改 Orchestrator 实例状态。
/// </summary>
[DisallowConcurrentExecution]
public sealed class AutomationJob : IJob
{
    private readonly AutomationTaskStore _store;
    private readonly ProfileStore _profiles;
    private readonly OperationOrchestrator _orchestrator;

    public AutomationJob(
        AutomationTaskStore store,
        ProfileStore profiles,
        OperationOrchestrator orchestrator)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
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
            // 读任务列表失败：任务本身没法写审计，只能进日志
            Serilog.Log.Error(ex, "读取自动化任务列表失败，本轮跳过");
            return;
        }

        foreach (var task in tasks)
        {
            // 每个任务单独隔离，避免一个任务抛异常导致后续任务全部不执行
            try
            {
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

    private async Task ExecuteOne(AutomationTask task, CancellationToken ct)
    {
        if (task == null) return;

        // 1) 定位域配置：找不到配置属于配置错误，必须显式报出来
        var profile = FindProfile(task.DomainProfileId);
        if (profile == null)
        {
            Serilog.Log.Error(
                "自动化任务缺少域配置 task={Task} profileId={ProfileId}",
                task.Name, task.DomainProfileId);
            return;
        }

        // 2) 组装请求。注意 Parameters 可能为 null（反序列化自旧数据）
        var parameters = task.Parameters ?? new Dictionary<string, string>();
        var targetDn = parameters.TryGetValue("TargetDn", out var dn) ? dn : string.Empty;

        var req = new OperationRequest(
            task.DomainProfileId,
            task.OperationName,
            targetDn,
            parameters);

        // 3) 审批策略：Required 时由 Orchestrator 拒绝未审批操作并写入审计
        var requireApproval = task.ApprovalPolicy == ApprovalPolicy.Required;

        var result = await _orchestrator
            .ExecuteAsync(profile, req, task.Simulate, requireApproval, ct)
            .ConfigureAwait(false);

        if (result.Success)
        {
            Serilog.Log.Information(
                "自动化任务完成 task={Task} op={Op} simulated={Simulated} dc={Dc} msg={Message}",
                task.Name, task.OperationName, result.Simulated, result.ActualDc, result.Message);
        }
        else
        {
            Serilog.Log.Warning(
                "自动化任务失败 task={Task} op={Op} msg={Message}",
                task.Name, task.OperationName, result.Message);
        }
    }

    private DomainProfile? FindProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return null;

        foreach (var p in _profiles.LoadAll())
        {
            if (string.Equals(p.Id, profileId, StringComparison.Ordinal)) return p;
        }
        return null;
    }
}