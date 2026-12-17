using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Tools.PasswordExpiry;
using AdManagerPro.Core.Tools.Reporting;
using Timer = System.Timers.Timer;

namespace AdManagerPro.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private Timer? _automationTimer;

    public ICommand SaveMailConfigCommand { get; private set; } = null!;
    public ICommand TestMailCommand { get; private set; } = null!;
    public ICommand StartAutomationCommand { get; private set; } = null!;
    public ICommand StopAutomationCommand { get; private set; } = null!;

    private string _smtpHost = "";
    public string SmtpHost { get => _smtpHost; set { _smtpHost = value; OnPropertyChanged(); } }
    private string _smtpPort = "25";
    public string SmtpPort { get => _smtpPort; set { _smtpPort = value; OnPropertyChanged(); } }
    private string _smtpFrom = "";
    public string SmtpFrom { get => _smtpFrom; set { _smtpFrom = value; OnPropertyChanged(); } }
    private string _smtpUser = "";
    public string SmtpUser { get => _smtpUser; set { _smtpUser = value; OnPropertyChanged(); } }
    private string _smtpPwd = "";
    public string SmtpPwd { get => _smtpPwd; set { _smtpPwd = value; OnPropertyChanged(); } }
    private bool _smtpUseSsl = true;
    public bool SmtpUseSsl { get => _smtpUseSsl; set { _smtpUseSsl = value; OnPropertyChanged(); } }
    private string _taskHour = "9";
    public string TaskHour { get => _taskHour; set { _taskHour = value; OnPropertyChanged(); } }
    private string _taskEmail = "";
    public string TaskEmail { get => _taskEmail; set { _taskEmail = value; OnPropertyChanged(); } }

    private void InitMailAutomationCommands()
    {
        SaveMailConfigCommand = new RelayCommand(_ => SaveMailConfig());
        TestMailCommand = new RelayCommand(async _ => await TestMailAsync());
        StartAutomationCommand = new RelayCommand(_ => StartAutomation());
        StopAutomationCommand = new RelayCommand(_ => StopAutomation());
    }

    private void LoadMailConfig() 
    { 
        var p = Path.Combine(AppContext.BaseDirectory, "mailconfig.txt"); 
        if (!File.Exists(p)) return; 
        try 
        { 
            var lines = File.ReadAllLines(p); 
            if (lines.Length >= 6) 
            { 
                SmtpHost = lines[0]; 
                SmtpPort = lines[1]; 
                SmtpFrom = lines[2]; 
                SmtpUser = lines[3]; 
                SmtpPwd = ProfileStore.Unprotect(lines[4]); 
                SmtpUseSsl = lines[5] == "1"; 
            } 
        } 
        catch { } 
    }

    private void SaveMailConfig() 
    { 
        try 
        { 
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "mailconfig.txt"), new[] { SmtpHost, SmtpPort, SmtpFrom, SmtpUser, ProfileStore.Protect(SmtpPwd), SmtpUseSsl ? "1" : "0" }); 
        } 
        catch { } 
    }

    private MailProfile GetMailProfile() => new() { SmtpHost = SmtpHost, SmtpPort = int.TryParse(SmtpPort, out var port) ? port : 25, UseStartTls = SmtpUseSsl, FromAddress = SmtpFrom, Username = SmtpUser, EncryptedPassword = ProfileStore.Protect(SmtpPwd) };

    private async Task TestMailAsync() 
    { 
        try 
        { 
            await new ReportMailSender().SendExcelAsync(GetMailProfile(), TaskEmail, "AD Pro 测试", "测试邮件", new byte[] { 1 }, "test.xlsx", null, default); 
            MessageBox.Show("发送成功"); 
        } 
        catch (Exception ex) { MessageBox.Show($"失败: {ex.Message}"); } 
    }

    private void StartAutomation() 
    { 
        if (_automationTimer != null) return; 
        if (!int.TryParse(TaskHour, out int h)) return; 
        _automationTimer = new Timer(60000); 
        _automationTimer.Elapsed += async (s, e) => 
        { 
            if (DateTime.Now.Hour == h && DateTime.Now.Minute == 0) 
            { 
                _automationTimer.Stop(); 
                await RunAutomationTaskAsync(); 
                _automationTimer.Start(); 
            } 
        }; 
        _automationTimer.Start(); 
    }

    private void StopAutomation() 
    { 
        _automationTimer?.Stop(); 
        _automationTimer = null; 
    }

    private async Task RunAutomationTaskAsync() 
    { 
        if (_currentSession == null) return; 
        var list = await new PasswordExpiryService(_sessions).QueryExpiringAsync(_currentSession.Profile, 7, default); 
        if (list.Count > 0) 
        { 
            var body = string.Join("<br>", list.Select(x => $"{x.SamAccountName}: {x.StatusText}")); 
            await new ReportMailSender().SendExcelAsync(GetMailProfile(), TaskEmail, "预警", body, new byte[] { 1 }, "a.xlsx", null, default); 
        } 
    }
}