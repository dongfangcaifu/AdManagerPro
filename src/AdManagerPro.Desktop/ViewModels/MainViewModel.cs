using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Compliance;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.CrossDomain;
using AdManagerPro.Core.Diagnostics;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Operations.Group;
using AdManagerPro.Core.Operations.User;
using AdManagerPro.Core.ThreatDetection;
using AdManagerPro.Core.Tools.BitLocker;
using AdManagerPro.Core.Tools.DomainJoin;
using AdManagerPro.Core.Tools.EmployeeId;
using AdManagerPro.Core.Tools.PasswordExpiry;
using AdManagerPro.Core.Tools.Reporting;
using AdManagerPro.Core.Utils;
using ClosedXML.Excel;
using Microsoft.Win32;
using Timer = System.Timers.Timer;

namespace AdManagerPro.Desktop.ViewModels;

// ================= 公用数据模型 =================
public class UiUserRecord
{
    public string Dn { get; set; } = "";
    public string SamAccountName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Description { get; set; } = "";
    public string EmployeeID { get; set; } = "";
    public string Email { get; set; } = "";
    public string PwdLastSet { get; set; } = "";
    public string Status { get; set; } = "";
    public string LastLogon { get; set; } = "";
}

public class UiComputerRecord
{
    public string Dn { get; set; } = "";
    public string Name { get; set; } = "";
    public string Os { get; set; } = "";
    public string Status { get; set; } = "";
    public string LastLogon { get; set; } = "";
}

public class UiGroupRecord
{
    public string Dn { get; set; } = "";
    public string Name { get; set; } = "";
}

public class UiMemberRecord
{
    public string Dn { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Status { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public string SamAccountName { get; set; } = "";
    public string EmployeeID { get; set; } = "";
    public string Email { get; set; } = "";
}

public class AdOrgUnitNode
{
    public string Name { get; set; } = "";
    public string Dn { get; set; } = "";
    public ObservableCollection<AdOrgUnitNode> Children { get; set; } = new();
}

public class AdObjectNode
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public string Dn { get; set; } = "";
    public string SamAccountName { get; set; } = "";
    public string Description { get; set; } = "";
    public string EmployeeID { get; set; } = "";
    public string Email { get; set; } = "";
    public string Status { get; set; } = "";
}

public class DeletedObjectRecord
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Dn { get; set; } = "";
    public string WhenChanged { get; set; } = "";
}

public class DcDiffRecord
{
    public string SamAccountName { get; set; } = "";
    public string DiffDetail { get; set; } = "";
}

public class ReportAttributeItem : INotifyPropertyChanged
{
    public string DisplayName { get; set; } = "";
    public string LdapAttribute { get; set; } = "";
    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public class AdSiteRecord
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Dn { get; set; } = "";
}

public class AdSubnetRecord
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Dn { get; set; } = "";
}

public class AdSiteLinkRecord
{
    public string Name { get; set; } = "";
    public string Sites { get; set; } = "";
    public string ReplicationInterval { get; set; } = "";
    public string Cost { get; set; } = "";
}

// ================= 主类 =================
public sealed partial class MainViewModel : INotifyPropertyChanged
{
    private readonly DomainSessionManager _sessions = new();
    private readonly ConnectivityDiagnostics _diag = new();
    private readonly OperationOrchestrator _orchestrator;
    private readonly ProfileStore _profileStore;
    private readonly ComplianceService _complianceService;
    private readonly AuditLogStore _auditStore;
    private readonly ApprovalStore _approvalStore;
    private readonly ApprovalService _approvalService;
    private readonly string _dbPath;

    private DomainSession? _currentSession;

    public MainViewModel()
    {
        // 统一数据库路径：桌面端与 Windows 服务必须打开同一个文件（%ProgramData%\AdManagerPro\admanager.db）
        _dbPath = DbPaths.Resolve();
        _profileStore = new ProfileStore(_dbPath);
        _complianceService = new ComplianceService(_sessions);
        _auditStore = new AuditLogStore(_dbPath);
        _approvalStore = new ApprovalStore(_dbPath);

        _orchestrator = new OperationOrchestrator(
            _sessions,
            OperationRegistry.CreateAll(),
            _auditStore,
            _approvalStore);

        _approvalService = new ApprovalService(_approvalStore, _orchestrator, _sessions, _profileStore);

        // 统一初始化所有模块的命令
        InitConnectionCommands();
        LoadDashboardCommand = new RelayCommand(async _ => await LoadDashboardAsync());
        InitUserCommands();
        InitGroupCommands();
        InitComputerCommands();
        InitHealthCommands();
        InitComplianceCommands();
        InitThreatCommands();
        InitBackupCommands();
        InitMailAutomationCommands();
        InitApprovalCommands();
        InitBatchCommands();

        LoadProfiles();
        LoadMailConfig();
        LoadReportAttributes();
    }

    private string _statusText = "就绪";
    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    private bool _simulate;
    public bool Simulate
    {
        get => _simulate;
        set { _simulate = value; OnPropertyChanged(); }
    }

    public ObservableCollection<string> AuditLogs { get; } = new();
    public ObservableCollection<DomainProfile> SavedProfiles { get; } = new();

    private DomainProfile? _selectedProfile;
    public DomainProfile? SelectedProfile
    {
        get => _selectedProfile;
        set { _selectedProfile = value; OnPropertyChanged(); }
    }

    public ObservableCollection<ReportAttributeItem> AvailableReportAttributes { get; } = new();
    public ObservableCollection<Dictionary<string, string>> ReportResults { get; } = new();

    // ============ 批量操作基础设施 ============
    private CancellationTokenSource? _batchCts;
    private BatchOperationResult? _lastBatchResult;

    private BatchProgress _batchProgress = new();
    public BatchProgress BatchProgress
    {
        get => _batchProgress;
        set { _batchProgress = value; OnPropertyChanged(); }
    }

    public ICommand CancelBatchCommand { get; private set; } = null!;
    public ICommand ExportBatchFailuresCommand { get; private set; } = null!;

    private void InitBatchCommands()
    {
        CancelBatchCommand = new RelayCommand(_ =>
        {
            try
            {
                _batchCts?.Cancel();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "取消批量任务失败");
            }
        });
        ExportBatchFailuresCommand = new RelayCommand(_ => ExportLastBatchFailures());
    }

    private void ExportLastBatchFailures()
    {
        if (_lastBatchResult == null || _lastBatchResult.Failures.Count == 0)
        {
            MessageBox.Show("上一次批量操作没有失败项。");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = "CSV|*.csv",
            FileName = $"BatchFailures_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dialog.ShowDialog() != true) return;
        _lastBatchResult.ExportFailuresCsv(dialog.FileName);
        AddLog("导出失败明细", dialog.FileName, $"共 {_lastBatchResult.Failures.Count} 条");
        MessageBox.Show($"已导出 {_lastBatchResult.Failures.Count} 条失败明细。");
    }

    private void BeginBatch(int total)
    {
        _batchCts?.Dispose();
        _batchCts = new CancellationTokenSource();
        _lastBatchResult = new BatchOperationResult
        {
            Total = total,
            BatchId = Guid.NewGuid().ToString("N").Substring(0, 8)
        };
        BatchProgress = new BatchProgress { Total = total };
    }

    private bool ShouldCancelBatch()
    {
        var cancelled = _batchCts?.IsCancellationRequested == true;
        if (cancelled) BatchProgress.Cancelled = true;
        return cancelled;
    }

    private void RecordBatchItem(bool success, string target, string reason, string currentItem)
    {
        if (_lastBatchResult == null) return;
        if (success)
        {
            _lastBatchResult.Success++;
            BatchProgress.Success++;
        }
        else
        {
            _lastBatchResult.Failed++;
            _lastBatchResult.Failures.Add(new BatchFailureRecord { Target = target, Reason = reason });
            BatchProgress.Failed++;
        }
        BatchProgress.Done++;
        BatchProgress.CurrentItem = currentItem;
        OnPropertyChanged(nameof(BatchProgress));
    }

    private void EndBatch()
    {
        _batchCts?.Dispose();
        _batchCts = null;
    }

    private void LoadReportAttributes()
    {
        AvailableReportAttributes.Add(new() { DisplayName = "SAM账号", LdapAttribute = "sAMAccountName", IsSelected = true });
        AvailableReportAttributes.Add(new() { DisplayName = "显示名", LdapAttribute = "displayName", IsSelected = true });
        AvailableReportAttributes.Add(new() { DisplayName = "邮箱", LdapAttribute = "mail", IsSelected = false });
        AvailableReportAttributes.Add(new() { DisplayName = "部门", LdapAttribute = "department", IsSelected = true });
        AvailableReportAttributes.Add(new() { DisplayName = "职位", LdapAttribute = "title", IsSelected = false });
        AvailableReportAttributes.Add(new() { DisplayName = "电话", LdapAttribute = "telephoneNumber", IsSelected = false });
        AvailableReportAttributes.Add(new() { DisplayName = "最后登录", LdapAttribute = "lastLogonTimestamp", IsSelected = true });
        AvailableReportAttributes.Add(new() { DisplayName = "DistinguishedName", LdapAttribute = "distinguishedName", IsSelected = false });
    }

        private void LoadProfiles()
    {
        SavedProfiles.Clear();
        CrossDomainList.Clear();
        foreach (var p in _profileStore.LoadAll())
        {
            if (p == null) continue;
            if (string.IsNullOrWhiteSpace(p.Name))
                p.Name = $"{p.Username}@{p.DomainDns}";
            if (string.IsNullOrWhiteSpace(p.Name))
                continue;
            SavedProfiles.Add(p);
            CrossDomainList.Add(p);
        }
    }

    private DomainProfile BuildProfile()
    {
        var profile = new DomainProfile
        {
            Name = string.IsNullOrWhiteSpace(Username) ? DomainDns : $"{Username}@{DomainDns}",
            DomainDns = DomainDns,
            BaseDn = LdapPath.ToDn(DomainDns),
            Username = Username,
            UseLdaps = UseLdaps,
            EncryptedPassword = ProfileStore.Protect(Password),
            AllowUntrustedCert = AllowUntrustedCert,
            MemberPrefix = MemberPrefix,
            MemberSuffix = MemberSuffix
        };

        var selected = NormalizeDcHost(SelectedDc);
        if (!string.IsNullOrWhiteSpace(selected) &&
            !profile.PreferredDcs.Contains(selected, StringComparer.OrdinalIgnoreCase))
        {
            profile.PreferredDcs.Add(selected);
        }

        var existing = _profileStore.LoadAll().FirstOrDefault(x =>
            string.Equals(x.DomainDns, profile.DomainDns, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Username, profile.Username, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            profile.Id = existing.Id;
            foreach (var dc in existing.PreferredDcs)
            {
                if (!string.IsNullOrWhiteSpace(dc) &&
                    !profile.PreferredDcs.Contains(dc, StringComparer.OrdinalIgnoreCase))
                {
                    profile.PreferredDcs.Add(dc);
                }
            }
        }
        return profile;
    }

    private void AddLog(string action, string target, string result)
    {
        AuditLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {action} | 目标: {target} | 结果: {result}");
        if (AuditLogs.Count > 100) AuditLogs.RemoveAt(100);
        try
        {
            _auditStore.Append(action, target, result, _currentSession?.CurrentDc ?? "", Simulate);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "AddLog 写 SQLite 失败 action={Action} target={Target}", action, target);
        }
    }

    private static string ParseFileTime(string? raw) =>
        long.TryParse(raw, out var ft) && ft > 0
            ? DateTime.FromFileTimeUtc(ft).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : "从未登录";

    // ================= 报表相关方法 =================
    public async Task RunReportAsync(string objectClass, string filter, List<string> attributes)
    {
        if (_currentSession == null) return;
        ReportResults.Clear();
        StatusText = "正在生成报表数据...";

        try
        {
            var fullFilter = $"(&(objectClass={objectClass}){filter})";
            await _currentSession.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, fullFilter, SearchScope.Subtree, attributes.ToArray());
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);

                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var row = new Dictionary<string, string>();
                    foreach (var attr in attributes)
                    {
                        row[attr] = entry.Attributes[attr]?.Count > 0 ? entry.Attributes[attr][0]?.ToString() ?? "" : "";
                    }
                    ReportResults.Add(row);
                }
                return true;
            }, default);
            StatusText = $"报表生成完成，共 {ReportResults.Count} 条数据。";
        }
        catch (Exception ex)
        {
            StatusText = "报表生成失败";
            MessageBox.Show($"生成失败: {ex.Message}");
            AddLog("数据报表", objectClass, $"失败: {ex.Message}");
        }
    }

    public void ExportReport()
    {
        if (ReportResults.Count == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Excel|*.xlsx", FileName = "Report.xlsx" };
        if (dialog.ShowDialog() != true) return;

        try
        {
            using var wb = new ClosedXML.Excel.XLWorkbook();
            var ws = wb.AddWorksheet("Report");
            var cols = ReportResults[0].Keys.ToList();

            for (int i = 0; i < cols.Count; i++)
            {
                ws.Cell(1, i + 1).Value = cols[i];
            }

            int r = 2;
            foreach (var row in ReportResults)
            {
                for (int i = 0; i < cols.Count; i++)
                {
                    ws.Cell(r, i + 1).Value = row[cols[i]];
                }
                r++;
            }
            wb.SaveAs(dialog.FileName);
            AddLog("数据报表", "导出Excel", "成功");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败: {ex.Message}");
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}