using System;
using System.Windows;
using AdManagerPro.Core.Logging;

namespace AdManagerPro.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        try { LogSetup.Init(AppContext.BaseDirectory); } catch { }
        base.OnStartup(e);
    }
}