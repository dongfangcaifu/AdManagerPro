using System;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Automation;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Operations.User;
using Quartz;

namespace AdManagerPro.Service;

public static class Program
{
    public static void Main(string[] args)
    {
        Host.CreateDefaultBuilder(args)
            .ConfigureServices(ConfigureServices)
            .Build()
            .Run();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // 与桌面端共用同一个 SQLite 文件（默认在程序目录下的 admanager.db）
        var dbPath = Path.Combine(AppContext.BaseDirectory, "admanager.db");

        // --- 存储层 ---
        services.AddSingleton(new ProfileStore(dbPath));
        services.AddSingleton(new AuditLogStore(dbPath));
        services.AddSingleton(new AutomationTaskStore(dbPath));

        // --- 会话层 ---
        services.AddSingleton<DomainSessionManager>();

        // --- 操作注册表：与桌面端保持一致的可用操作集合 ---
        services.AddSingleton<IAdOperation, DisableUserOperation>();
        services.AddSingleton<IAdOperation, UnlockUserOperation>();

        // --- 编排器（单例：持有会话与审批状态） ---
        services.AddSingleton<OperationOrchestrator>(sp =>
            new OperationOrchestrator(
                sp.GetRequiredService<DomainSessionManager>(),
                sp.GetServices<IAdOperation>(),
                sp.GetRequiredService<AuditLogStore>()));

        // --- Quartz 定时调度 ---
        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("AutomationJob");
            q.AddJob<Jobs.AutomationJob>(opts => opts.WithIdentity(jobKey));
            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("AutomationJob-trigger")
                .WithCronSchedule("0 0/5 * * * ?"));   // 每 5 分钟扫描一次启用的任务
        });
        services.AddQuartzHostedService(o => o.WaitForJobsToComplete = true);

        services.AddHostedService<Worker>();
    }
}