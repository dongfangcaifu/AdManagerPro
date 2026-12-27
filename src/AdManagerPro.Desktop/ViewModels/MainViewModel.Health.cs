using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Diagnostics;
using AdManagerPro.Core.Tools.Reporting;
using Timer = System.Timers.Timer;

namespace AdManagerPro.Desktop.ViewModels;

public class DcHealthServiceRecord
{
    public string DcName { get; set; } = "";
    public string ServiceName { get; set; } = "";
    public string Status { get; set; } = "";
    public bool IsHealthy => Status.Equals("正常", StringComparison.OrdinalIgnoreCase)
                          || Status.Equals("Running", StringComparison.OrdinalIgnoreCase)
                          || Status.Equals("可达", StringComparison.OrdinalIgnoreCase);
}

public class DcHealthDnsRecord
{
    public string DcName { get; set; } = "";
    public string RecordType { get; set; } = "";
    public string RecordName { get; set; } = "";
    public string Status { get; set; } = "";

    public bool IsHealthy =>
        Status.Equals("正常", StringComparison.OrdinalIgnoreCase)
        || Status.StartsWith("正常（", StringComparison.OrdinalIgnoreCase)
        || Status.StartsWith("跳过", StringComparison.OrdinalIgnoreCase)
        || Status.Contains("单标签域常见", StringComparison.OrdinalIgnoreCase);
}

public class DcHealthReplicationRecord
{
    public string SourceDc { get; set; } = "";
    public string DestinationDc { get; set; } = "";
    public string NamingContext { get; set; } = "";
    public int FailureCount { get; set; }
    public string LastSuccessTime { get; set; } = "";
    public string ErrorDetail { get; set; } = "";
    public bool IsHealthy => FailureCount == 0;
}

public class DcSecurityEventRecord
{
    public string DcName { get; set; } = "";
    public int EventId { get; set; }
    public string EventType { get; set; } = "";
    public string AccountName { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public DateTime TimeGenerated { get; set; }
    public string Message { get; set; } = "";
}

public class FixSuggestion
{
    public string ProblemType { get; set; } = "";
    public string Description { get; set; } = "";
    public string Command { get; set; } = "";
    public bool CanExecuteRemotely { get; set; }
    public string TargetDc { get; set; } = "";
}

public sealed partial class MainViewModel
{
    private Timer? _healthCheckTimer;
    private string? _lastHealthHtml;

    private readonly HashSet<string> _lastHealthFailedKeys = new();
    private List<string> _newFailedItems = new();
    private List<string> _lastHealthCommands = new();
    private bool _hasRunHealthCheckOnce;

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

    private void StartHealthCheckPlan()
    {
        if (_healthCheckTimer != null) return;
        if (!int.TryParse(HealthCheckHour, out int hour)) return;

        _healthCheckTimer = new Timer(60000);
        _healthCheckTimer.Elapsed += async (s, e) =>
        {
            if (DateTime.Now.Hour == hour && DateTime.Now.Minute == 0)
            {
                _healthCheckTimer.Stop();
                await Application.Current.Dispatcher.InvokeAsync(async () =>
                {
                    await RunHealthCheckAsync();
                    await CheckAndSendAlertsAsync();
                });
                _healthCheckTimer.Start();
            }
        };
        _healthCheckTimer.Start();
        StatusText = $"自动化巡检计划已启动：每天 {hour} 点执行。";
        AddLog("自动巡检计划", "系统", "已启动");
    }

    private void StopHealthCheckPlan()
    {
        if (_healthCheckTimer == null) return;
        _healthCheckTimer.Stop();
        _healthCheckTimer.Dispose();
        _healthCheckTimer = null;
        StatusText = "自动化巡检计划已停止。";
        AddLog("自动巡检计划", "系统", "已停止");
    }

    private async Task CheckAndSendAlertsAsync()
    {
        var failedDns = HealthDnsRecords.Where(x => !x.IsHealthy).ToList();
        var failedReplications = HealthReplications.Where(x => !x.IsHealthy).ToList();

        if (failedDns.Count == 0 && failedReplications.Count == 0) return;

        var html = BuildHealthHtml();
        if (string.IsNullOrEmpty(html) || string.IsNullOrWhiteSpace(SmtpHost) || string.IsNullOrWhiteSpace(TaskEmail)) return;

        try
        {
            await new ReportMailSender().SendExcelAsync(
                GetMailProfile(), TaskEmail,
                $"⚠️ AD 域控健康告警 - {DateTime.Now:yyyy-MM-dd HH:mm}",
                html, new byte[] { 1 }, "dummy.xlsx", null, default);
            AddLog("自动巡检", "告警发送", "成功：已向管理员发送健康告警邮件。");
        }
        catch (Exception ex) { AddLog("自动巡检", "告警发送", $"失败: {ex.Message}"); }
    }

    private async Task RunHealthCheckAsync()
    {
        if (_currentSession == null) { MessageBox.Show("请先连接"); return; }
        StatusText = "正在执行多 DC 并行健康检查...";
        try
        {
            HealthServices.Clear();
            HealthDnsRecords.Clear();
            HealthReplications.Clear();
            FixSuggestions.Clear();

            var profile = _currentSession.Profile;
            string username = profile.Username ?? "";
            string password = "";
            try
            {
                password = ProfileStore.Unprotect(profile.EncryptedPassword);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "解密域配置密码失败 profileId={ProfileId}", profile.Id);
            }

            var dcs = _dcAddressMap.Keys
                .Select(NormalizeDcHost)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (dcs.Count == 0)
            {
                dcs = AvailableDcs
                    .Select(NormalizeDcHost)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (dcs.Count == 0)
            {
                var current = _currentSession.CurrentDc;
                if (!string.IsNullOrWhiteSpace(current)) dcs.Add(current);
                else if (!string.IsNullOrWhiteSpace(profile.DomainDns)) dcs.Add(profile.DomainDns);
            }

            if (dcs.Count == 0)
            {
                MessageBox.Show("未发现可用 DC，请先在连接设置中执行发现可用 DC。");
                return;
            }

            StatusText = $"1/3 并行检查 {dcs.Count} 台 DC（最多 4 台并发）...";

            var nativeSvc = new NativeDiagnosticService();
            var sem = new SemaphoreSlim(4);
            var tasks = dcs.Select(async dc =>
            {
                await sem.WaitAsync();
                try { return await nativeSvc.RunForDcAsync(profile, dc, username, password, default); }
                finally { sem.Release(); }
            }).ToList();

            var results = await Task.WhenAll(tasks);

            var allCommands = new List<string>();
            foreach (var r in results)
            {
                allCommands.AddRange(r.Commands);

                foreach (var c in r.Checks)
                {
                    if (c.Tool == "reachability" && c.Status != "Pass")
                    {
                        HealthDnsRecords.Add(new DcHealthDnsRecord
                        {
                            DcName = r.Dc,
                            RecordType = "DC 可达性",
                            RecordName = "389",
                            Status = c.Detail
                        });
                    }
                    else if (c.Tool == "dcdiag")
                    {
                        var type = c.Item switch
                        {
                            "DNS 测试" => "dcdiag DNS",
                            "SYSVOL/NetLogon" => "dcdiag NetLogon",
                            "Advertising" => "dcdiag Advertising",
                            "Services" => "dcdiag Services",
                            _ => "dcdiag"
                        };
                        HealthDnsRecords.Add(new DcHealthDnsRecord
                        {
                            DcName = string.IsNullOrWhiteSpace(c.Dc) ? r.Dc : c.Dc,
                            RecordType = type,
                            RecordName = c.Item,
                            Status = c.Status == "Pass" ? "正常" : c.Detail
                        });
                    }
                    else if (c.Tool == "w32tm" || c.Tool == "ldap-time")
                    {
                        HealthDnsRecords.Add(new DcHealthDnsRecord
                        {
                            DcName = string.IsNullOrWhiteSpace(c.Dc) ? r.Dc : c.Dc,
                            RecordType = "时间偏差",
                            RecordName = c.Tool,
                            Status = c.Status == "Pass" ? $"正常（{c.Detail}）" : c.Detail
                        });
                    }
                }

                foreach (var rep in r.Replications)
                {
                    HealthReplications.Add(new DcHealthReplicationRecord
                    {
                        SourceDc = rep.SourceDc,
                        DestinationDc = rep.DestinationDc,
                        NamingContext = rep.NamingContext,
                        FailureCount = rep.FailureCount,
                        LastSuccessTime = rep.LastSuccessTime,
                        ErrorDetail = rep.ErrorDetail
                    });
                }
            }

            StatusText = "2/3 查询域级 SRV 记录与 FSMO 角色...";
            await PopulateDnsSrvRecordsAsync();
            var fsmo = await nativeSvc.RunFsmoAsync(profile, dcs[0], username, password, default);
            allCommands.Add(fsmo.Command);
            HealthDnsRecords.Add(new DcHealthDnsRecord
            {
                DcName = string.IsNullOrWhiteSpace(fsmo.Dc) ? dcs[0] : fsmo.Dc,
                RecordType = "FSMO",
                RecordName = "netdom query fsmo",
                Status = fsmo.Status == "Pass" ? "正常" : fsmo.Detail
            });

            _lastHealthCommands = allCommands
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            StatusText = "3/3 生成修复建议并对比上次巡检...";
            GenerateFixSuggestions();
            UpdateHealthComparison();

            var failedDns = HealthDnsRecords.Count(x => !x.IsHealthy);
            var failedRepl = HealthReplications.Count(x => !x.IsHealthy);
            StatusText = $"域控健康检查完成：检查 {dcs.Count} 台 DC；异常 {failedDns} 项，复制异常 {failedRepl} 项，建议 {FixSuggestions.Count} 条";
            AddLog("健康检查", $"并行检查 {dcs.Count} 台 DC", StatusText);
        }
        catch (Exception ex)
        {
            StatusText = $"健康检查失败: {ex.Message}";
            AddLog("健康检查", "失败", ex.Message);
        }
    }

    private void UpdateHealthComparison()
    {
        var currentMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in HealthDnsRecords.Where(x => !x.IsHealthy))
        {
            var key = $"DNS|{d.DcName}|{d.RecordType}|{d.RecordName}|{d.Status}";
            currentMap[key] = $"{d.DcName} {d.RecordType} {d.RecordName}: {d.Status}";
        }

        foreach (var r in HealthReplications.Where(x => !x.IsHealthy))
        {
            var key = $"REPL|{r.SourceDc}|{r.DestinationDc}|{r.NamingContext}|{r.FailureCount}|{r.ErrorDetail}";
            currentMap[key] = $"{r.SourceDc} -> {r.DestinationDc} [{r.NamingContext}] 失败 {r.FailureCount}: {r.ErrorDetail}";
        }

        if (_hasRunHealthCheckOnce)
        {
            _newFailedItems = currentMap
                .Where(kv => !_lastHealthFailedKeys.Contains(kv.Key))
                .Select(kv => kv.Value)
                .ToList();
        }
        else _newFailedItems = new List<string>();

        _lastHealthFailedKeys.Clear();
        foreach (var k in currentMap.Keys) _lastHealthFailedKeys.Add(k);
        _hasRunHealthCheckOnce = true;
    }

    private async Task PopulateDnsSrvRecordsAsync()
    {
        try
        {
            var domain = _currentSession?.Profile.DomainDns ?? "";
            if (string.IsNullOrWhiteSpace(domain)) return;

            var lookup = new DnsClient.LookupClient();
            var q1 = $"_ldap._tcp.dc._msdcs.{domain}";
            var res = await lookup.QueryAsync(q1, DnsClient.QueryType.SRV);

            if (res.HasError || !res.Answers.SrvRecords().Any())
            {
                var q2 = $"_ldap._tcp.{domain}";
                res = await lookup.QueryAsync(q2, DnsClient.QueryType.SRV);
                if (res.HasError || !res.Answers.SrvRecords().Any())
                {
                    HealthDnsRecords.Add(new DcHealthDnsRecord
                    {
                        DcName = "域级",
                        RecordType = "SRV",
                        RecordName = q1,
                        Status = "未找到 SRV 记录（单标签域常见，可手动首选 DC）"
                    });
                    return;
                }
            }

            foreach (var rec in res.Answers.SrvRecords())
            {
                HealthDnsRecords.Add(new DcHealthDnsRecord
                {
                    DcName = "域级",
                    RecordType = "SRV",
                    RecordName = rec.Target.Value.TrimEnd('.'),
                    Status = "正常"
                });
            }
        }
        catch (Exception ex)
        {
            HealthDnsRecords.Add(new DcHealthDnsRecord
            {
                DcName = "域级",
                RecordType = "SRV",
                RecordName = "查询异常",
                Status = ex.Message
            });
        }
    }

    private string BuildHealthHtml()
    {
        var sb = new StringBuilder();
        sb.AppendLine("<html><head><meta charset='utf-8'><style>");
        sb.AppendLine("body{font-family:Arial;margin:20px;} table{border-collapse:collapse;width:100%;margin-bottom:20px;}");
        sb.AppendLine("th,td{border:1px solid #ddd;padding:6px;vertical-align:top;} th{background:#0078D7;color:white;}");
        sb.AppendLine(".bad{color:#DC3545;font-weight:bold;} .ok{color:#28A745;}");
        sb.AppendLine("pre{background:#f6f6f6;padding:10px;border:1px solid #ddd;white-space:pre-wrap;}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h2>AD 域控健康巡检报告</h2>");
        sb.AppendLine($"<p>生成时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}；域: {WebUtility.HtmlEncode(_currentSession?.Profile.DomainDns ?? "")}</p>");

        sb.AppendLine("<h3>DNS / DC 服务 / 共享 / 时间偏差</h3><table><tr><th>域控</th><th>类型</th><th>检查项</th><th>状态</th></tr>");
        foreach (var d in HealthDnsRecords)
        {
            var cls = d.IsHealthy ? "ok" : "bad";
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(d.DcName)}</td><td>{WebUtility.HtmlEncode(d.RecordType)}</td><td>{WebUtility.HtmlEncode(d.RecordName)}</td><td class='{cls}'>{WebUtility.HtmlEncode(d.Status)}</td></tr>");
        }
        sb.AppendLine("</table>");

        sb.AppendLine("<h3>复制健康（repadmin /showrepl 细化）</h3><table><tr><th>源 DC</th><th>目标 DC</th><th>分区</th><th>失败次数</th><th>最后成功</th><th>详情</th></tr>");
        foreach (var r in HealthReplications)
        {
            var cls = r.IsHealthy ? "ok" : "bad";
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(r.SourceDc)}</td><td>{WebUtility.HtmlEncode(r.DestinationDc)}</td><td>{WebUtility.HtmlEncode(r.NamingContext)}</td><td class='{cls}'>{r.FailureCount}</td><td>{WebUtility.HtmlEncode(r.LastSuccessTime)}</td><td>{WebUtility.HtmlEncode(r.ErrorDetail)}</td></tr>");
        }
        sb.AppendLine("</table>");

        sb.AppendLine("<h3>修复建议</h3><table><tr><th>问题类型</th><th>描述</th><th>建议命令</th><th>目标 DC</th></tr>");
        foreach (var f in FixSuggestions)
        {
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(f.ProblemType)}</td><td>{WebUtility.HtmlEncode(f.Description)}</td><td><code>{WebUtility.HtmlEncode(f.Command)}</code></td><td>{WebUtility.HtmlEncode(f.TargetDc)}</td></tr>");
        }
        sb.AppendLine("</table>");

        sb.AppendLine("<h3>与上次巡检相比新增失败项</h3>");
        if (_newFailedItems.Count == 0) sb.AppendLine("<p>无新增失败项（或首次巡检）。</p>");
        else
        {
            sb.AppendLine("<ul>");
            foreach (var item in _newFailedItems) sb.AppendLine($"<li>{WebUtility.HtmlEncode(item)}</li>");
            sb.AppendLine("</ul>");
        }

        sb.AppendLine("<details><summary>本次巡检命令原文</summary><pre>");
        if (_lastHealthCommands.Count == 0) sb.AppendLine("(无)");
        else foreach (var cmd in _lastHealthCommands) sb.AppendLine(WebUtility.HtmlEncode(cmd));
        sb.AppendLine("</pre></details>");

        sb.AppendLine("</body></html>");
        _lastHealthHtml = sb.ToString();
        return _lastHealthHtml;
    }

    private void GenerateHealthHtml()
    {
        if (HealthDnsRecords.Count == 0 && HealthReplications.Count == 0 && FixSuggestions.Count == 0)
        {
            MessageBox.Show("请先执行健康检查。");
            return;
        }

        var html = BuildHealthHtml();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "HTML文件|*.html",
            FileName = $"AD_Health_{DateTime.Now:yyyyMMdd_HHmmss}.html"
        };
        if (dialog.ShowDialog() == true)
        {
            File.WriteAllText(dialog.FileName, html, Encoding.UTF8);
            StatusText = $"健康报告已导出至 {dialog.FileName}";
            AddLog("生成健康报告", dialog.FileName, "成功");
        }
    }

    private async Task SendHealthReportAsync()
    {
        if (string.IsNullOrEmpty(_lastHealthHtml)) BuildHealthHtml();
        if (string.IsNullOrEmpty(_lastHealthHtml) || string.IsNullOrWhiteSpace(SmtpHost) || string.IsNullOrWhiteSpace(TaskEmail))
        {
            MessageBox.Show("请先配置邮件或执行健康检查。");
            return;
        }

        try
        {
            await new ReportMailSender().SendExcelAsync(
                GetMailProfile(), TaskEmail,
                $"AD 域控健康巡检报告 - {DateTime.Now:yyyy-MM-dd}",
                _lastHealthHtml, new byte[] { 1 }, "dummy.xlsx", null, default);
            StatusText = "健康报告邮件已发送";
            AddLog("发送健康报告", TaskEmail, "成功");
        }
        catch (Exception ex)
        {
            StatusText = $"发送失败: {ex.Message}";
            AddLog("发送健康报告", TaskEmail, $"失败: {ex.Message}");
        }
    }

    private void GenerateFixSuggestions()
    {
        FixSuggestions.Clear();

        foreach (var d in HealthDnsRecords.Where(x => !x.IsHealthy))
        {
            string command;
            string problemType;

            if (d.RecordType == "DC 可达性")
            {
                problemType = "DC 不可达";
                command = $"Test-NetConnection -ComputerName {d.DcName} -Port 389";
            }
            else if (d.RecordType == "时间偏差")
            {
                problemType = "时间偏差";
                command = "w32tm /resync";
            }
            else if (d.RecordType == "FSMO")
            {
                problemType = "FSMO";
                command = "netdom query fsmo";
            }
            else if (d.RecordType == "SRV")
            {
                problemType = "DNS SRV";
                command = $"dcdiag /s:{d.DcName} /test:DNS /v";
            }
            else if (d.RecordType.Contains("dcdiag", StringComparison.OrdinalIgnoreCase))
            {
                problemType = d.RecordType;
                var test = d.RecordType switch
                {
                    "dcdiag DNS" => "/test:DNS",
                    "dcdiag NetLogon" => "/test:netlogons",
                    "dcdiag Advertising" => "/test:advertising",
                    "dcdiag Services" => "/test:services",
                    _ => "/test:DNS"
                };
                command = $"dcdiag /s:{d.DcName} {test} /v";
            }
            else
            {
                problemType = d.RecordType;
                command = $"dcdiag /s:{d.DcName} /test:DNS /v";
            }

            FixSuggestions.Add(new FixSuggestion
            {
                ProblemType = problemType,
                Description = $"{d.DcName} {d.RecordType} {d.RecordName}: {d.Status}",
                Command = command,
                CanExecuteRemotely = false,
                TargetDc = d.DcName
            });
        }

        foreach (var r in HealthReplications.Where(x => !x.IsHealthy))
        {
            var target = string.IsNullOrWhiteSpace(r.DestinationDc) ? r.SourceDc : r.DestinationDc;
            FixSuggestions.Add(new FixSuggestion
            {
                ProblemType = "复制异常",
                Description = $"{r.SourceDc} -> {r.DestinationDc} [{r.NamingContext}] 失败 {r.FailureCount}: {r.ErrorDetail}",
                Command = $"repadmin /showrepl {target} /homeserver:{target} /csv",
                CanExecuteRemotely = false,
                TargetDc = target
            });
        }

        StatusText = $"已生成 {FixSuggestions.Count} 条修复建议。";
    }

    private void CopyFixCommand()
    {
        if (SelectedFixSuggestion == null) return;
        try
        {
            System.Windows.Clipboard.SetText(SelectedFixSuggestion.Command);
            StatusText = "修复命令已复制到剪贴板。";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "复制修复命令到剪贴板失败");
        }
    }

    private async Task ExecuteRemoteFixAsync()
    {
        if (SelectedFixSuggestion == null || !SelectedFixSuggestion.CanExecuteRemotely || Simulate) return;
        try
        {
            StatusText = "正在执行修复命令...";
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {SelectedFixSuggestion.Command}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(psi);
            var output = await process!.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            StatusText = "修复命令执行完成。";
            AddLog("修复执行", SelectedFixSuggestion.TargetDc, "成功");
            MessageBox.Show($"命令执行结果：\n\n{output}\n{error}", "执行结果");
        }
        catch (Exception ex)
        {
            StatusText = $"执行失败: {ex.Message}";
        }
    }
}