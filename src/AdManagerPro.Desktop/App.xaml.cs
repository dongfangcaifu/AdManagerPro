using System;
using System.Windows;
using AdManagerPro.Core.Logging;

namespace AdManagerPro.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            LogSetup.Init(AppContext.BaseDirectory);
        }
        catch (Exception ex)
        {
            // 日志系统还没初始化，Serilog 此刻是静默 Logger：这里补一条到调试输出，避免完全无声。
            System.Diagnostics.Debug.WriteLine($"日志初始化失败: {ex}");
        }
        base.OnStartup(e);
    }
}