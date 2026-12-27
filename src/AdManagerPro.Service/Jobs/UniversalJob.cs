using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Operations;
using Microsoft.Extensions.DependencyInjection;
using Quartz;

namespace AdManagerPro.Service.Jobs;

public sealed class UniversalJob : IJob
{
    private readonly IServiceProvider _sp;

    public UniversalJob(IServiceProvider sp) => _sp = sp;

    public async Task Execute(IJobExecutionContext context)
    {
        var type = context.JobDetail.JobDataMap.GetString("ExecType");
        if (string.IsNullOrEmpty(type))
            throw new NotSupportedException("ExecType 未配置");

        switch (type)
        {
            case "ReportMail":
                await RunReportMailAsync(context);
                break;
            case "GpoBackup":
                await RunGpoOperationAsync(context, "GpoBackup");
                break;
            case "GpoRestore":
                await RunGpoOperationAsync(context, "GpoRestore");
                break;
            default:
                throw new NotSupportedException($"未知任务类型：{type}");
        }
    }

    private async Task RunReportMailAsync(IJobExecutionContext context)
    {
        var profileStore = _sp.GetRequiredService<ProfileStore>();
        var orchestrator = _sp.GetRequiredService<OperationOrchestrator>();

        var domain = context.JobDetail.JobDataMap.GetString("DomainDns") ?? "";
        var profile = profileStore.LoadAll().FirstOrDefault(p =>
            string.Equals(p.DomainDns, domain, StringComparison.OrdinalIgnoreCase));
        if (profile == null)
            throw new InvalidOperationException($"ReportMail 找不到域配置: {domain}");

        var parameters = BuildParameters(context);
        if (!parameters.ContainsKey("DomainDns"))
            parameters["DomainDns"] = profile.DomainDns;

        var req = new OperationRequest(profile.Id, "ReportMail", "mail", parameters);
        var result = await orchestrator.ExecuteAsync(
            profile, req,
            simulate: false,
            requireApproval: false,
            context.CancellationToken);

        LogResult("ReportMail", result);
    }

    private async Task RunGpoOperationAsync(IJobExecutionContext context, string operationName)
    {
        var profileStore = _sp.GetRequiredService<ProfileStore>();
        var orchestrator = _sp.GetRequiredService<OperationOrchestrator>();

        var domain = context.JobDetail.JobDataMap.GetString("DomainDns") ?? "";
        var profile = profileStore.LoadAll().FirstOrDefault(p =>
            string.Equals(p.DomainDns, domain, StringComparison.OrdinalIgnoreCase));
        if (profile == null)
            throw new InvalidOperationException($"{operationName} 找不到域配置: {domain}");

        var parameters = BuildParameters(context);
        if (!parameters.ContainsKey("DomainDns") && !string.IsNullOrEmpty(profile.DomainDns))
            parameters["DomainDns"] = profile.DomainDns;

        var backupDir = parameters.TryGetValue("BackupDir", out var dir) ? dir : "";
        var req = new OperationRequest(profile.Id, operationName, backupDir, parameters);

        var result = await orchestrator.ExecuteAsync(
            profile, req,
            simulate: false,
            requireApproval: false,
            context.CancellationToken);

        LogResult(operationName, result);
    }

    private static Dictionary<string, string> BuildParameters(IJobExecutionContext context)
    {
        var parameters = new Dictionary<string, string>();
        foreach (var key in context.JobDetail.JobDataMap.Keys)
        {
            if (key == "ExecType") continue;
            parameters[key] = context.JobDetail.JobDataMap.Get(key)?.ToString() ?? "";
        }
        return parameters;
    }

    private static void LogResult(string operationName, OperationResult result)
    {
        if (result.Success)
            Serilog.Log.Information("{Op} 完成 msg={Msg}", operationName, result.Message);
        else
            Serilog.Log.Warning("{Op} 失败 msg={Msg}", operationName, result.Message);
    }
}