using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Automation;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Reports;
using AdManagerPro.Core.Tools.PasswordExpiry;
using AdManagerPro.Core.Tools.Reporting;

namespace AdManagerPro.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private AutomationTaskStore? _automationTaskStore;
    private AutomationTaskStore TaskStore => _automationTaskStore ??= new AutomationTaskStore(_dbPath);

    public ObservableCollection<AutomationTask> AutomationTasks { get; } = new();

    public ICommand SaveMailConfigCommand { get; private set; } = null!;
    public ICommand TestMailCommand { get; private set; } = null!;
    public ICommand StartAutomationCommand { get; private set; } = null!;
    public ICommand StopAutomationCommand { get; private set; } = null!;
    public ICommand RefreshAutomationTasksCommand { get; private set; } = null!;
    public ICommand ToggleAutomationTaskCommand { get; private set; } = null!;
    public ICommand DeleteAutomationTaskCommand { get; private set; } = null!;
    public ICommand RunAutomationTaskNowCommand { get; private set; } = null!;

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

    private AutomationTask? _selectedAutomationTask;
    public AutomationTask? SelectedAutomationTask
    {
        get => _selectedAutomationTask;
        set { _selectedAutomationTask = value; OnPropertyChanged(); }
    }

    private void InitMailAutomationCommands()
    {
        SaveMailConfigCommand = new RelayCommand(_ => SaveMailConfig());
        TestMailCommand = new RelayCommand(async _ => await TestMailAsync());
        StartAutomationCommand = new RelayCommand(async _ => await SaveAndEnablePasswordExpiryTaskAsync());
        StopAutomationCommand = new RelayCommand(_ => DisablePasswordExpiryTask());
        RefreshAutomationTasksCommand = new RelayCommand(_ => LoadAutomationTasks());
        ToggleAutomationTaskCommand = new RelayCommand(_ => ToggleSelectedAutomationTask());
        DeleteAutomationTaskCommand = new RelayCommand(_ => DeleteSelectedAutomationTask());
        RunAutomationTaskNowCommand = new RelayCommand(async _ => await RunSelectedAutomationTaskNowAsync());

        LoadAutomationTasks();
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
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "读取邮件配置失败");
        }
    }

    private void SaveMailConfig()
    {
        try
        {
            File.WriteAllLines(
                Path.Combine(AppContext.BaseDirectory, "mailconfig.txt"),
                new[] { SmtpHost, SmtpPort, SmtpFrom, SmtpUser, ProfileStore.Protect(SmtpPwd), SmtpUseSsl ? "1" : "0" });
            MessageBox.Show("邮件配置已保存。");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存邮件配置失败: {ex.Message}");
        }
    }

    private MailProfile GetMailProfile() => new()
    {
        SmtpHost = SmtpHost,
        SmtpPort = int.TryParse(SmtpPort, out var port) ? port : 25,
        UseStartTls = SmtpUseSsl,
        FromAddress = SmtpFrom,
        Username = SmtpUser,
        EncryptedPassword = ProfileStore.Protect(SmtpPwd)
    };

    private async Task TestMailAsync()
    {
        try
        {
            await new ReportMailSender().SendExcelAsync(
                GetMailProfile(), TaskEmail, "AD Pro 测试", "测试邮件",
                new byte[] { 1 }, "test.xlsx", null, default);
            AddLog("测试邮件", TaskEmail, "成功");
            MessageBox.Show("发送成功");
        }
        catch (Exception ex)
        {
            AddLog("测试邮件", TaskEmail, $"失败: {ex.Message}");
            MessageBox.Show($"失败: {ex.Message}");
        }
    }

    private void LoadAutomationTasks()
    {
        AutomationTasks.Clear();
        try
        {
            foreach (var t in TaskStore.LoadAll().OrderByDescending(t => t.Enabled).ThenBy(t => t.Name))
                AutomationTasks.Add(t);
            StatusText = $"已加载 {AutomationTasks.Count} 个自动化任务";
        }
        catch (Exception ex)
        {
            StatusText = $"加载自动化任务失败: {ex.Message}";
        }
    }

    private DomainProfile? FindProfileForTask(AutomationTask task)
    {
        if (!string.IsNullOrWhiteSpace(task.DomainProfileId))
        {
            var p = _profileStore.LoadAll().FirstOrDefault(x =>
                string.Equals(x.Id, task.DomainProfileId, StringComparison.Ordinal));
            if (p != null) return p;
        }
        if (_currentSession != null) return _currentSession.Profile;
        return SavedProfiles.FirstOrDefault();
    }

    private async Task SaveAndEnablePasswordExpiryTaskAsync()
    {
        var profile = _currentSession?.Profile ?? SavedProfiles.FirstOrDefault();
        if (profile == null)
        {
            MessageBox.Show("请先连接域控或保存域档案。");
            return;
        }
        if (string.IsNullOrWhiteSpace(TaskEmail))
        {
            MessageBox.Show("请填写预警收件人邮箱。");
            return;
        }

        int hour = int.TryParse(TaskHour, out var h) && h >= 0 && h <= 23 ? h : 9;

        var task = TaskStore.LoadAll().FirstOrDefault(t =>
            string.Equals(t.Name, "密码过期预警", StringComparison.Ordinal));
        if (task == null)
        {
            task = new AutomationTask { Name = "密码过期预警" };
        }

        task.DomainProfileId = profile.Id;
        task.OperationName = "PasswordExpiryMail";
        task.CronExpression = $"0 0 {hour} * * ?";
        task.Enabled = true;
        task.Simulate = Simulate;
        task.ApprovalPolicy = ApprovalPolicy.Optional;
        task.MailTo = TaskEmail;
        task.ReportName = "PasswordExpiry";
        task.Parameters = new Dictionary<string, string>
        {
            ["MailProfileJson"] = JsonSerializer.Serialize(GetMailProfile()),
            ["To"] = TaskEmail,
            ["Subject"] = "密码过期预警",
            ["Days"] = "7",
            ["AttachmentName"] = "PasswordExpiry.xlsx"
        };

        TaskStore.Save(task);
        LoadAutomationTasks();
        AddUiLog("保存自动化任务", task.Name, $"已启用，每天 {hour} 点由后台服务调度");
        MessageBox.Show($"已保存并启用“密码过期预警”任务，每天 {hour} 点由后台服务统一调度。\n\n请确保 AdManagerPro.Service 正在运行。", "已保存");
        await Task.CompletedTask;
    }

    private void DisablePasswordExpiryTask()
    {
        var task = TaskStore.LoadAll().FirstOrDefault(t =>
            string.Equals(t.Name, "密码过期预警", StringComparison.Ordinal));
        if (task == null)
        {
            MessageBox.Show("未找到“密码过期预警”任务。");
            return;
        }

        task.Enabled = false;
        TaskStore.Save(task);
        LoadAutomationTasks();
        AddUiLog("停用自动化任务", task.Name, "已停用");
        MessageBox.Show("“密码过期预警”任务已停用。");
    }

    private void ToggleSelectedAutomationTask()
    {
        if (SelectedAutomationTask == null)
        {
            MessageBox.Show("请先选中一个任务。");
            return;
        }

        SelectedAutomationTask.Enabled = !SelectedAutomationTask.Enabled;
        TaskStore.Save(SelectedAutomationTask);
        LoadAutomationTasks();
        AddUiLog("切换自动化任务", SelectedAutomationTask.Name,
            SelectedAutomationTask.Enabled ? "已启用" : "已停用");
    }

    private void DeleteSelectedAutomationTask()
    {
        if (SelectedAutomationTask == null)
        {
            MessageBox.Show("请先选中一个任务。");
            return;
        }

        if (MessageBox.Show($"确定删除任务 {SelectedAutomationTask.Name} 吗？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var name = SelectedAutomationTask.Name;
        TaskStore.Delete(SelectedAutomationTask.Id);
        LoadAutomationTasks();
        AddUiLog("删除自动化任务", name, "成功");
    }

    private async Task RunSelectedAutomationTaskNowAsync()
    {
        if (SelectedAutomationTask == null)
        {
            MessageBox.Show("请先选中一个任务。");
            return;
        }

        await RunTaskNowAsync(SelectedAutomationTask);
    }

    private async Task RunTaskNowAsync(AutomationTask task)
    {
        var profile = FindProfileForTask(task);
        if (profile == null)
        {
            MessageBox.Show("找不到任务对应的域配置，请先连接或保存域档案。");
            return;
        }

        var parameters = task.Parameters != null
            ? new Dictionary<string, string>(task.Parameters)
            : new Dictionary<string, string>();

        var operationName = task.OperationName;
        var targetDn = parameters.TryGetValue("TargetDn", out var dn) ? dn : string.Empty;

        try
        {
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
                    .QueryExpiringAsync(profile, days, default);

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

                parameters["ColumnsJson"] = JsonSerializer.Serialize(columns);
                parameters["ReportRowsJson"] = JsonSerializer.Serialize(rows);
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

            var req = new OperationRequest(profile.Id, operationName, targetDn, parameters);
            var requireApproval = task.ApprovalPolicy == ApprovalPolicy.Required;
            var result = await _orchestrator.ExecuteAsync(
                profile, req, task.Simulate, requireApproval, default);

            AddUiLog($"立即运行任务", task.Name, result.Message);
            MessageBox.Show(result.Message, result.Success ? "执行完成" : "执行失败",
                MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AddUiLog("立即运行任务", task.Name, $"异常: {ex.Message}");
            MessageBox.Show($"执行异常: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}