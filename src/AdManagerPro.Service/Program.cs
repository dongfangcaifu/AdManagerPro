using Serilog;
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
using AdManagerPro.Core.Tools.Reporting;
using Quartz;

namespace AdManagerPro.Service;

public static class Program
{
    public static void Main(string[] args)
    {
        var logDir = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(logDir);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(logDir, "service-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30)
            .CreateLogger();

        try
        {
            Host.CreateDefaultBuilder(args)
                .ConfigureServices(ConfigureServices)
                .Build()
                .Run();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Service 崩溃退出");
            throw;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // 与桌面端共用同一个 SQLite 文件（%ProgramData%\AdManagerPro\admanager.db，可用 ADMANAGERPRO_DB 覆盖）
        var dbPath = DbPaths.Resolve();

        // --- 存储层 ---
        services.AddSingleton(new ProfileStore(dbPath));
        services.AddSingleton(new AuditLogStore(dbPath));
        services.AddSingleton(new ApprovalStore(dbPath));
        services.AddSingleton(new AutomationTaskStore(dbPath));

        // --- 会话层 ---
        services.AddSingleton<DomainSessionManager>();

        // --- 操作注册表：与桌面端共用同一份清单，避免两边注册集合漂移 ---
        services.AddSingleton<ReportMailSender>();

        // --- 编排器（单例：持有会话与审批状态） ---
        services.AddSingleton<OperationOrchestrator>(sp =>
            new OperationOrchestrator(
                sp.GetRequiredService<DomainSessionManager>(),
                OperationRegistry.CreateAll(),
                sp.GetRequiredService<AuditLogStore>(), sp.GetRequiredService<ApprovalStore>()));

        // --- Quartz 定时调度 ---
        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("AutomationJob");
            q.AddJob<Jobs.AutomationJob>(opts => opts.WithIdentity(jobKey));
            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("AutomationJob-trigger")
                .WithCronSchedule("0 * * * * ?"));   // 每分钟扫描一次启用的任务（任务自身按 CronExpression 判断是否到点）
        });
        services.AddQuartzHostedService(o => o.WaitForJobsToComplete = true);

        services.AddHostedService<Worker>();
    }
}