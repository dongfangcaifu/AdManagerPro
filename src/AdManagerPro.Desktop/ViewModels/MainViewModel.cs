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
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Diagnostics;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Compliance;
using AdManagerPro.Core.CrossDomain;
using AdManagerPro.Core.ThreatDetection;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Operations.User;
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
public class UiUserRecord { public string Dn { get; set; } = ""; public string SamAccountName { get; set; } = ""; public string DisplayName { get; set; } = ""; public string Description { get; set; } = ""; public string EmployeeID { get; set; } = ""; public string Email { get; set; } = ""; public string PwdLastSet { get; set; } = ""; public string Status { get; set; } = ""; public string LastLogon { get; set; } = ""; }
public class UiComputerRecord { public string Dn { get; set; } = ""; public string Name { get; set; } = ""; public string Os { get; set; } = ""; public string Status { get; set; } = ""; public string LastLogon { get; set; } = ""; }
public class UiGroupRecord { public string Dn { get; set; } = ""; public string Name { get; set; } = ""; }
public class UiMemberRecord { public string Dn { get; set; } = ""; public string Name { get; set; } = ""; public string Type { get; set; } = ""; public string Status { get; set; } = ""; public bool IsEnabled { get; set; } = true; }
public class AdOrgUnitNode { public string Name { get; set; } = ""; public string Dn { get; set; } = ""; public ObservableCollection<AdOrgUnitNode> Children { get; set; } = new(); }
public class AdObjectNode { public string Type { get; set; } = ""; public string Name { get; set; } = ""; public string Dn { get; set; } = ""; public string SamAccountName { get; set; } = ""; public string Description { get; set; } = ""; public string EmployeeID { get; set; } = ""; public string Email { get; set; } = ""; public string Status { get; set; } = ""; }
public class DeletedObjectRecord { public string Name { get; set; } = ""; public string Type { get; set; } = ""; public string Dn { get; set; } = ""; public string WhenChanged { get; set; } = ""; }
public class DcDiffRecord { public string SamAccountName { get; set; } = ""; public string DiffDetail { get; set; } = ""; }
public class ReportAttributeItem : INotifyPropertyChanged { public string DisplayName { get; set; } = ""; public string LdapAttribute { get; set; } = ""; private bool _isSelected; public bool IsSelected { get => _isSelected; set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); } } public event PropertyChangedEventHandler? PropertyChanged; }
public class AdSiteRecord { public string Name { get; set; } = ""; public string Description { get; set; } = ""; public string Dn { get; set; } = ""; }
public class AdSubnetRecord { public string Name { get; set; } = ""; public string Description { get; set; } = ""; public string Dn { get; set; } = ""; }
public class AdSiteLinkRecord { public string Name { get; set; } = ""; public string Sites { get; set; } = ""; public string ReplicationInterval { get; set; } = ""; public string Cost { get; set; } = ""; }

// ================= 主类 =================
public sealed partial class MainViewModel : INotifyPropertyChanged
{
    private readonly DomainSessionManager _sessions = new();
    private readonly ConnectivityDiagnostics _diag = new();
    private readonly OperationOrchestrator _orchestrator;
    private readonly ProfileStore _profileStore;
    private readonly ComplianceService _complianceService;
    private readonly AuditLogStore _auditStore;
    private readonly string _dbPath;
    
    private DomainSession? _currentSession;

    public MainViewModel()
    {
        _dbPath = Path.Combine(AppContext.BaseDirectory, "admanager.db");
        _profileStore = new ProfileStore(_dbPath);
        _complianceService = new ComplianceService(_sessions);
        _auditStore = new AuditLogStore(_dbPath);
        _orchestrator = new OperationOrchestrator(_sessions, new IAdOperation[] { new DisableUserOperation(), new UnlockUserOperation(), new ResetPasswordOperation(), new CreateUserOperation(), new MoveUserOperation(), new ForcePasswordChangeOperation(), new SetPasswordNeverExpiresOperation(), new SetWorkstationsOperation(), new UpdateUserAttributesOperation(), new RestoreObjectOperation(), new ImportUserOperation(), new RestoreBackupObjectOperation() }, _auditStore);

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

        LoadProfiles();
        LoadMailConfig();
        LoadReportAttributes();
    }

    private string _statusText = "就绪";
    public string StatusText { get => _statusText; set { _statusText = value; OnPropertyChanged(); } }
    private bool _simulate;
    public bool Simulate { get => _simulate; set { _simulate = value; OnPropertyChanged(); } }
    
    public ObservableCollection<string> AuditLogs { get; } = new();
    public ObservableCollection<DomainProfile> SavedProfiles { get; } = new();
    private DomainProfile? _selectedProfile;
    public DomainProfile? SelectedProfile { get => _selectedProfile; set { _selectedProfile = value; OnPropertyChanged(); } }
    public ObservableCollection<ReportAttributeItem> AvailableReportAttributes { get; } = new();
    public ObservableCollection<Dictionary<string, string>> ReportResults { get; } = new();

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
            SavedProfiles.Add(p); 
            CrossDomainList.Add(p);
        } 
    }

    private DomainProfile BuildProfile()
    {
        var profile = new DomainProfile { DomainDns = DomainDns, BaseDn = LdapPath.ToDn(DomainDns), Username = Username, UseLdaps = UseLdaps, EncryptedPassword = ProfileStore.Protect(Password) };
        if (!string.IsNullOrWhiteSpace(SelectedDc)) profile.PreferredDcs.Add(SelectedDc);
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

    private static string ParseFileTime(string? raw) => long.TryParse(raw, out var ft) && ft > 0 ? DateTime.FromFileTimeUtc(ft).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "从未登录";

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
    private void OnPropertyChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}