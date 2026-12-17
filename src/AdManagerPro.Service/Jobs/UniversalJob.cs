using System;
using System.Threading.Tasks;
using AdManagerPro.Core.Automation;
using Quartz;

namespace AdManagerPro.Service.Jobs;

/// <summary>
/// 通用任务入口（按 JobDataMap 的 ExecType 分派）。
/// 目前只保留可编译的占位分派：未实现的能力必须显式抛 NotSupportedException，
/// 不允许静默返回成功（否则会产生"看起来成功但什么都没做"的假象）。
/// </summary>
public sealed class UniversalJob : IJob
{
    private readonly IServiceProvider _sp;

    public UniversalJob(IServiceProvider sp) => _sp = sp;

    public Task Execute(IJobExecutionContext context)
    {
        var type = context.JobDetail.JobDataMap.GetString("ExecType");

        switch (type)
        {
            case "GpoBackup":
                throw BuildNotSupported("GPO 备份", "GpoBackupService 依赖 GPMGMTLib COM 组件，当前版本已屏蔽");

            case "ReportMail":
                throw BuildNotSupported("报表邮件", "ReportMailSender 尚未接入 UniversalJob");

            default:
                throw new NotSupportedException($"未知任务类型：{type ?? "(null)"}");
        }
    }

    private static NotSupportedException BuildNotSupported(string feature, string reason)
        => new NotSupportedException($"{feature} 尚未可用：{reason}。");

    // 说明：以下两个方法的原实现分别调用了 GpoBackupService.BackupAll（该类整体在 #if FALSE 内，
    // 编译期根本不存在）和仅注释描述的空方法。为避免"编译通过但运行即炸"，
    // 这里改为在 Execute 里显式抛 NotSupportedException，让调度日志能明确记录跳过原因。
}