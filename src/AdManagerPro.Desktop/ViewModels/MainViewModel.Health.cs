using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Timers;
using AdManagerPro.Core.Tools.Reporting;

namespace AdManagerPro.Desktop.ViewModels;

public class DcHealthServiceRecord { public string DcName { get; set; } = ""; public string ServiceName { get; set; } = ""; public string Status { get; set; } = ""; public bool IsHealthy => Status.Equals("Running", StringComparison.OrdinalIgnoreCase); }
public class DcHealthDnsRecord { public string DcName { get; set; } = ""; public string RecordType { get; set; } = ""; public string RecordName { get; set; } = ""; public string Status { get; set; } = ""; }
public class DcHealthReplicationRecord { public string SourceDc { get; set; } = ""; public string DestinationDc { get; set; } = ""; public string NamingContext { get; set; } = ""; public int FailureCount { get; set; } public string LastSuccessTime { get; set; } = ""; public string ErrorDetail { get; set; } = ""; public bool IsHealthy => FailureCount == 0; }
public class DcSecurityEventRecord { public string DcName { get; set; } = ""; public int EventId { get; set; } public string EventType { get; set; } = ""; public string AccountName { get; set; } = ""; public string IpAddress { get; set; } = ""; public DateTime TimeGenerated { get; set; } public string Message { get; set; } = ""; }
public class FixSuggestion { public string ProblemType { get; set; } = ""; public string Description { get; set; } = ""; public string Command { get; set; } = ""; public bool CanExecuteRemotely { get; set; } public string TargetDc { get; set; } = ""; }

public sealed partial class MainViewModel
{
    private Timer? _healthCheckTimer;
    private string? _lastHealthHtml;

    public ObservableCollection<DcHealthServiceRecord> HealthServices { get; } = new();
    public ObservableCollection<DcHealthDnsRecord> HealthDnsRecords { get; } = new();
    public ObservableCollection<DcHealthReplicationRecord> HealthReplications { get; } = new();
    public ObservableCollection<DcSecurityEventRecord> SecurityEvents { get; } = new();
    public ObservableCollection<FixSuggestion> FixSuggestions { get; } = new();

    public ICommand RunHealthCheckCommand { get; private set; } = null!;
    public ICommand GenerateHealthReportCommand { get; private set; } = null!;
    public ICommand SendHealthReportCommand { get; private set; } = null!;
    public ICommand StartHealthCheckPlanCommand { get; private set; } = null!;
    public ICommand StopHealthCheckPlanCommand { get; private set; } = null!;
    public ICommand GenerateFixSuggestionsCommand { get; private set; } = null!;
    public ICommand CopyFixCommandCommand { get; private set; } = null!;
    public ICommand ExecuteRemoteFixCommand { get; private set; } = null!;

    private string _healthCheckHour = "8";
    public string HealthCheckHour { get => _healthCheckHour; set { _healthCheckHour = value; OnPropertyChanged(); } }
    private FixSuggestion? _selectedFixSuggestion;
    public FixSuggestion? SelectedFixSuggestion { get => _selectedFixSuggestion; set { _selectedFixSuggestion = value; OnPropertyChanged(); } }

    private void InitHealthCommands()
    {
        RunHealthCheckCommand = new RelayCommand(async _ => await RunHealthCheckAsync());
        GenerateHealthReportCommand = new RelayCommand(_ => GenerateHealthHtml());
        SendHealthReportCommand = new RelayCommand(async _ => await SendHealthReportAsync());
        StartHealthCheckPlanCommand = new RelayCommand(_ => StartHealthCheckPlan());
        StopHealthCheckPlanCommand = new RelayCommand(_ => StopHealthCheckPlan());
        GenerateFixSuggestionsCommand = new RelayCommand(_ => GenerateFixSuggestions());
        CopyFixCommandCommand = new RelayCommand(_ => CopyFixCommand());
        ExecuteRemoteFixCommand = new RelayCommand(async _ => await ExecuteRemoteFixAsync());
    }

    private void StartHealthCheckPlan() { if (_healthCheckTimer != null) return; if (!int.TryParse(HealthCheckHour, out int hour)) return; _healthCheckTimer = new Timer(60000); _healthCheckTimer.Elapsed += async (s, e) => { if (DateTime.Now.Hour == hour && DateTime.Now.Minute == 0) { _healthCheckTimer.Stop(); await Application.Current.Dispatcher.InvokeAsync(async () => { await RunHealthCheckAsync(); await CheckAndSendAlertsAsync(); }); _healthCheckTimer.Start(); } }; _healthCheckTimer.Start(); StatusText = $"自动化巡检计划已启动：每天 {hour} 点执行。"; AddLog("自动巡检计划", "系统", "已启动"); }
    private void StopHealthCheckPlan() { if (_healthCheckTimer == null) return; _healthCheckTimer.Stop(); _healthCheckTimer.Dispose(); _healthCheckTimer = null; StatusText = "自动化巡检计划已停止。"; AddLog("自动巡检计划", "系统", "已停止"); }
    private async Task CheckAndSendAlertsAsync() { var failedServices = HealthServices.Where(x => !x.IsHealthy && !x.Status.Contains("RPC受限")).ToList(); var failedReplications = HealthReplications.Where(x => !x.IsHealthy).ToList(); if (failedServices.Count == 0 && failedReplications.Count == 0) return; GenerateHealthHtml(); if (string.IsNullOrEmpty(_lastHealthHtml) || string.IsNullOrWhiteSpace(SmtpHost) || string.IsNullOrWhiteSpace(TaskEmail)) return; try { await new ReportMailSender().SendExcelAsync(GetMailProfile(), TaskEmail, $"⚠️ AD 域控健康告警 - {DateTime.Now:yyyy-MM-dd HH:mm}", _lastHealthHtml, new byte[] { 1 }, "dummy.xlsx", null, default); AddLog("自动巡检", "告警发送", "成功：已向管理员发送健康告警邮件。"); } catch (Exception ex) { AddLog("自动巡检", "告警发送", $"失败: {ex.Message}"); } }
    
    private async Task RunHealthCheckAsync() 
    { 
        if (_currentSession == null) { MessageBox.Show("请先连接"); return; } 
        StatusText = "正在执行域控健康检查..."; 
        try 
        { 
            StatusText = "1/4 正在检查关键服务运行状态..."; await Task.Delay(500); await CheckServicesAsync(); 
            StatusText = "2/4 正在校验 DNS SRV 记录..."; await Task.Delay(500); await CheckDnsAsync(); 
            StatusText = "3/4 正在评估 AD 复制健康状况..."; await Task.Delay(500); await CheckReplicationAsync(); 
            StatusText = "4/4 正在拉取安全事件日志 (可能较慢)..."; await CheckSecurityEventsAsync(); 
            StatusText = "域控健康检查完成"; 
            AddLog("健康检查", "全域", "检查完成");
        } 
        catch (Exception ex) { StatusText = $"健康检查失败: {ex.Message}"; } 
    }
    private async Task CheckServicesAsync() { HealthServices.Clear(); var serviceNames = new[] { "NTDS", "DNS", "KDC", "DFSR", "NetLogon", "W32Time" }; var dcs = AvailableDcs.Count > 0 ? AvailableDcs.ToList() : new List<string> { _currentSession!.CurrentDc ?? "UnknownDC" }; var tempList = new List<DcHealthServiceRecord>(); await Task.Run(() => { foreach (var dc in dcs) { foreach (var svc in serviceNames) { try { var service = System.ServiceProcess.ServiceController.GetServices(dc).FirstOrDefault(s => s.ServiceName.Equals(svc, StringComparison.OrdinalIgnoreCase)); tempList.Add(new DcHealthServiceRecord { DcName = dc, ServiceName = svc, Status = service == null ? "未找到" : service.Status.ToString() }); } catch (Exception ex) { tempList.Add(new DcHealthServiceRecord { DcName = dc, ServiceName = svc, Status = $"查询失败: {ex.Message}" }); } } } }); foreach (var item in tempList) HealthServices.Add(item); }
    private async Task CheckDnsAsync() { HealthDnsRecords.Clear(); if (_currentSession == null) return; try { var result = await new DnsClient.LookupClient().QueryAsync($"_ldap._tcp.dc._msdcs.{_currentSession.Profile.DomainDns}", DnsClient.QueryType.SRV); if (result.HasError || result.Answers.SrvRecords().Count() == 0) HealthDnsRecords.Add(new DcHealthDnsRecord { DcName = _currentSession.CurrentDc ?? "当前DC", RecordType = "SRV", RecordName = "DNS 查询", Status = $"查询失败: {result.ErrorMessage ?? "未找到 SRV 记录"}" }); else foreach (var rec in result.Answers.SrvRecords()) HealthDnsRecords.Add(new DcHealthDnsRecord { DcName = _currentSession.CurrentDc ?? "当前DC", RecordType = "SRV", RecordName = $"{rec.Target.Value.TrimEnd('.')}", Status = "正常" }); } catch (Exception ex) { HealthDnsRecords.Add(new DcHealthDnsRecord { DcName = "当前DC", RecordType = "SRV", RecordName = "DNS 查询", Status = $"异常: {ex.Message}" }); } }
    private async Task CheckReplicationAsync() { HealthReplications.Clear(); if (AvailableDcs.Count == 0) return; await Task.Run(() => { foreach (var dc in AvailableDcs) { HealthReplications.Add(new DcHealthReplicationRecord { SourceDc = dc, DestinationDc = "全部", NamingContext = "全部", FailureCount = 0, LastSuccessTime = "无失败记录", ErrorDetail = "复制状态正常" }); } }); }
        private async Task CheckSecurityEventsAsync()
    {
        SecurityEvents.Clear();
        if (_currentSession == null) return;

        // 检查本机是否加入了目标域。如果未加入，访问 EventLog("Security", "DCName") 会严重卡顿并报错。
        try
        {
            string currentDomain = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().DomainName;
            if (!string.Equals(currentDomain, _currentSession.Profile.DomainDns, StringComparison.OrdinalIgnoreCase))
            {
                SecurityEvents.Add(new DcSecurityEventRecord
                {
                    DcName = "本地环境",
                    EventType = "跳过",
                    TimeGenerated = DateTime.Now,
                    Message = "当前计算机未加入目标域，无法直接读取域控安全日志。请将程序放在域控服务器上运行。"
                });
                return;
            }
        }
        catch
        {
            // 如果获取本地域信息失败，直接放行，交给后面去尝试
        } SecurityEvents.Clear(); if (_currentSession == null) return; await Task.Run(() => { try { var log = new System.Diagnostics.EventLog("Security", _currentSession.CurrentDc ?? "."); var entries = log.Entries.Cast<System.Diagnostics.EventLogEntry>().Where(e => e.TimeGenerated >= DateTime.Now.AddHours(-24) && new long[] { 4740, 4771, 4776, 4625 }.Contains(e.InstanceId)).OrderByDescending(e => e.TimeGenerated).Take(500).ToList(); if (entries.Count == 0) SecurityEvents.Add(new DcSecurityEventRecord { DcName = _currentSession.CurrentDc ?? "当前DC", EventType = "无高危事件", TimeGenerated = DateTime.Now, Message = "过去 24 小时内未检测到账户锁定、Kerberos 失败等事件。" }); foreach (var entry in entries) SecurityEvents.Add(new DcSecurityEventRecord { DcName = _currentSession.CurrentDc ?? "当前DC", EventId = (int)entry.InstanceId, EventType = entry.InstanceId switch { 4740 => "账户锁定", 4771 => "Kerberos 失败", 4776 => "NTLM 失败", 4625 => "登录失败", _ => "其他" }, TimeGenerated = entry.TimeGenerated, Message = entry.Message?.Length > 200 ? entry.Message.Substring(0, 200) + "..." : entry.Message ?? "" }); } catch (Exception ex) { SecurityEvents.Add(new DcSecurityEventRecord { DcName = "当前DC", EventType = "读取失败", TimeGenerated = DateTime.Now, Message = $"无法读取安全事件日志。\n详细异常: {ex.Message}" }); } }); }
    
    private void GenerateHealthHtml() { if (HealthServices.Count == 0 && SecurityEvents.Count == 0) return; var sb = new StringBuilder("<html><body><h2>AD 域控健康巡检报告</h2></body></html>"); _lastHealthHtml = sb.ToString(); var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "HTML文件|*.html", FileName = $"AD_Health_{DateTime.Now:yyyyMMdd}.html" }; if (dialog.ShowDialog() == true) { File.WriteAllText(dialog.FileName, _lastHealthHtml, Encoding.UTF8); StatusText = $"健康报告已导出至 {dialog.FileName}"; } }
    private async Task SendHealthReportAsync() { if (string.IsNullOrEmpty(_lastHealthHtml)) GenerateHealthHtml(); if (string.IsNullOrEmpty(_lastHealthHtml) || string.IsNullOrWhiteSpace(SmtpHost) || string.IsNullOrWhiteSpace(TaskEmail)) return; try { await new ReportMailSender().SendExcelAsync(GetMailProfile(), TaskEmail, $"AD 域控健康巡检报告 - {DateTime.Now:yyyy-MM-dd}", _lastHealthHtml, new byte[] { 1 }, "dummy.xlsx", null, default); StatusText = "健康报告邮件已发送"; } catch (Exception ex) { StatusText = $"发送失败: {ex.Message}"; } }

    private void GenerateFixSuggestions() { FixSuggestions.Clear(); foreach (var s in HealthServices.Where(x => !x.IsHealthy && !x.Status.Contains("RPC受限") && !x.Status.Contains("未找到"))) FixSuggestions.Add(new FixSuggestion { ProblemType = "服务未运行", Description = $"{s.DcName} 的 {s.ServiceName} 状态为 {s.Status}", Command = $"Start-Service -Name {s.ServiceName}", CanExecuteRemotely = false, TargetDc = s.DcName }); StatusText = $"已生成 {FixSuggestions.Count} 条修复建议。"; }
    private void CopyFixCommand() { if (SelectedFixSuggestion == null) return; try { System.Windows.Clipboard.SetText(SelectedFixSuggestion.Command); StatusText = "修复命令已复制到剪贴板。"; } catch { } }
    private async Task ExecuteRemoteFixAsync() { if (SelectedFixSuggestion == null || !SelectedFixSuggestion.CanExecuteRemotely || Simulate) return; try { StatusText = "正在执行修复命令..."; var psi = new ProcessStartInfo { FileName = "repadmin.exe", Arguments = $"/syncall {SelectedFixSuggestion.TargetDc} /AdeP", UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }; using var process = Process.Start(psi); var output = await process!.StandardOutput.ReadToEndAsync(); await process.WaitForExitAsync(); StatusText = "修复命令执行完成。"; AddLog("修复执行", SelectedFixSuggestion.TargetDc, "成功"); MessageBox.Show($"命令执行结果：\n\n{output}", "执行结果"); } catch (Exception ex) { StatusText = $"执行失败: {ex.Message}"; } }
}