using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Backup;
using Microsoft.Win32;

namespace AdManagerPro.Desktop.ViewModels;

public class BackupPreviewItem
{
    public bool IsSelected { get; set; } = true;
    public string Name { get; set; } = "";
    public string ObjectClass { get; set; } = "";
    public string ActionStatus { get; set; } = "";
    public string DifferenceDetail { get; set; } = "";
    public string Dn { get; set; } = "";

    public string SourceDn { get; set; } = "";
    public string Guid { get; set; } = "";
    public string SamAccountName { get; set; } = "";
    public string Status { get; set; } = "";
    public string TombstoneDn { get; set; } = "";
    public bool IsDeletedObject { get; set; }
    public List<string> DiffAttributes { get; set; } = new();
}

public class BackupFileRecord
{
    public string BackupId { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string BackupType { get; set; } = "Full";
    public int ObjectCount { get; set; }
    public string Status { get; set; } = "";
    public BackupMetadata? Metadata { get; set; }
}

public sealed partial class MainViewModel
{
    private BackupMetadataStore? _backupMetadataStore;
    private BackupService? _backupService;
    private BackupRestoreService? _backupRestoreService;

    private BackupMetadataStore BackupStore => _backupMetadataStore ??= new BackupMetadataStore(_dbPath);
    private BackupService BackupSvc => _backupService ??= new BackupService(BackupStore);
    private BackupRestoreService RestoreSvc => _backupRestoreService ??= new BackupRestoreService(BackupStore);

    public ObservableCollection<BackupFileRecord> BackupFiles { get; } = new();
    public ObservableCollection<BackupPreviewItem> BackupPreviewList { get; } = new();
    public ObservableCollection<BackupRestoreRecord> BackupRestoreHistory { get; } = new();

    public List<string> BackupModes { get; } = new() { "全量", "增量" };
    public List<string> ConflictPolicies { get; } = new() { "覆盖", "跳过", "重命名" };

    public ICommand RefreshBackupsCommand { get; private set; } = null!;
    public ICommand ParseBackupCommand { get; private set; } = null!;
    public ICommand RestoreFromBackupCommand { get; private set; } = null!;
    public ICommand BackupOuCommand { get; private set; } = null!;
    public ICommand OpenBackupFolderCommand { get; private set; } = null!;

    private BackupFileRecord? _selectedBackupFile;
    public BackupFileRecord? SelectedBackupFile
    {
        get => _selectedBackupFile;
        set
        {
            _selectedBackupFile = value;
            OnPropertyChanged();
            BackupPreviewList.Clear();
            BackupSummary = "请点击[验证备份]解析文件并比对差异";
        }
    }

    private string _backupSummary = "";
    public string BackupSummary
    {
        get => _backupSummary;
        set { _backupSummary = value; OnPropertyChanged(); }
    }

    private string _backupTargetOu = "OU=Sales,DC=iauto,DC=com";
    public string BackupTargetOu
    {
        get => _backupTargetOu;
        set { _backupTargetOu = value; OnPropertyChanged(); }
    }

    private string _restoreTargetOu = "OU=Restored,DC=iauto,DC=com";
    public string RestoreTargetOu
    {
        get => _restoreTargetOu;
        set { _restoreTargetOu = value; OnPropertyChanged(); }
    }

    private string _selectedBackupMode = "全量";
    public string SelectedBackupMode
    {
        get => _selectedBackupMode;
        set { _selectedBackupMode = value; OnPropertyChanged(); }
    }

    private string _selectedConflictPolicy = "覆盖";
    public string SelectedConflictPolicy
    {
        get => _selectedConflictPolicy;
        set { _selectedConflictPolicy = value; OnPropertyChanged(); }
    }

    private bool _restoreOnlyDifferences = true;
    public bool RestoreOnlyDifferences
    {
        get => _restoreOnlyDifferences;
        set { _restoreOnlyDifferences = value; OnPropertyChanged(); }
    }

    private bool _restoreObjectLocation = false;
    public bool RestoreObjectLocation
    {
        get => _restoreObjectLocation;
        set { _restoreObjectLocation = value; OnPropertyChanged(); }
    }

    private string _backupDashboardLastTime = "无";
    public string BackupDashboardLastTime
    {
        get => _backupDashboardLastTime;
        set { _backupDashboardLastTime = value; OnPropertyChanged(); }
    }

    private string _backupDashboardLastObjectCount = "0";
    public string BackupDashboardLastObjectCount
    {
        get => _backupDashboardLastObjectCount;
        set { _backupDashboardLastObjectCount = value; OnPropertyChanged(); }
    }

    private string _backupDashboardLastStatus = "无";
    public string BackupDashboardLastStatus
    {
        get => _backupDashboardLastStatus;
        set { _backupDashboardLastStatus = value; OnPropertyChanged(); }
    }

    private string _backupDashboardFailedCount = "0";
    public string BackupDashboardFailedCount
    {
        get => _backupDashboardFailedCount;
        set { _backupDashboardFailedCount = value; OnPropertyChanged(); }
    }

    private string _backupDashboardRestoreCount = "0";
    public string BackupDashboardRestoreCount
    {
        get => _backupDashboardRestoreCount;
        set { _backupDashboardRestoreCount = value; OnPropertyChanged(); }
    }

    private string _backupDashboardLastRestoreTime = "无";
    public string BackupDashboardLastRestoreTime
    {
        get => _backupDashboardLastRestoreTime;
        set { _backupDashboardLastRestoreTime = value; OnPropertyChanged(); }
    }

    private void InitBackupCommands()
    {
        RefreshBackupsCommand = new RelayCommand(_ => RefreshBackups());
        ParseBackupCommand = new RelayCommand(async _ => await ValidateBackupAsync());
        RestoreFromBackupCommand = new RelayCommand(async _ => await RestoreFromBackupAsync());
        BackupOuCommand = new RelayCommand(async _ => await BackupOuAsync());
        OpenBackupFolderCommand = new RelayCommand(_ => OpenBackupFolder());

        RefreshBackups();
    }

    private void OpenBackupFolder()
    {
        var dir = BackupService.BackupDirectory;
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start("explorer.exe", dir);
    }

    private void RefreshBackups()
    {
        BackupFiles.Clear();
        try
        {
            var metadataList = BackupStore.GetAll();
            var byPath = new Dictionary<string, BackupMetadata>(StringComparer.OrdinalIgnoreCase);

            foreach (var m in metadataList)
            {
                if (!string.IsNullOrEmpty(m.FilePath)) byPath[m.FilePath] = m;

                BackupFiles.Add(new BackupFileRecord
                {
                    BackupId = m.Id,
                    FilePath = m.FilePath,
                    FileName = m.FileName,
                    Timestamp = ParseLocalTime(m.CreatedAtUtc),
                    BackupType = m.BackupType,
                    ObjectCount = m.ObjectCount,
                    Status = m.Status,
                    Metadata = m
                });
            }

            if (Directory.Exists(BackupService.BackupDirectory))
            {
                foreach (var file in Directory.GetFiles(BackupService.BackupDirectory, "*.json"))
                {
                    if (byPath.ContainsKey(file)) continue;
                    var info = new FileInfo(file);
                    BackupFiles.Add(new BackupFileRecord
                    {
                        BackupId = "",
                        FilePath = file,
                        FileName = info.Name,
                        Timestamp = info.CreationTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        BackupType = info.Name.StartsWith("Backup_Inc_", StringComparison.OrdinalIgnoreCase) ? "Incremental" : "Full",
                        ObjectCount = 0,
                        Status = "未登记",
                        Metadata = null
                    });
                }
            }

            var ordered = BackupFiles.OrderByDescending(b => b.Timestamp).ToList();
            BackupFiles.Clear();
            foreach (var b in ordered) BackupFiles.Add(b);

            RefreshBackupDashboard();
            StatusText = $"已加载 {BackupFiles.Count} 个备份文件";
        }
        catch (Exception ex)
        {
            StatusText = $"加载备份失败: {ex.Message}";
        }
    }

    private void RefreshBackupDashboard()
    {
        try
        {
            var stats = BackupStore.GetDashboardStats();
            BackupDashboardLastTime = stats.LastBackupUtc.HasValue
                ? stats.LastBackupUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                : "无";
            BackupDashboardLastObjectCount = stats.LastObjectCount.ToString();
            BackupDashboardLastStatus = string.IsNullOrWhiteSpace(stats.LastStatus) ? "无" : stats.LastStatus;
            BackupDashboardFailedCount = stats.FailedCount.ToString();
            BackupDashboardRestoreCount = stats.RestoreCount.ToString();
            BackupDashboardLastRestoreTime = stats.LastRestoreUtc.HasValue
                ? stats.LastRestoreUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                : "无";

            var history = BackupStore.GetRestoreHistory(20);
            BackupRestoreHistory.Clear();
            foreach (var h in history) BackupRestoreHistory.Add(h);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "刷新备份恢复历史失败");
        }
    }

    private static string ParseLocalTime(string? utc)
    {
        if (string.IsNullOrWhiteSpace(utc)) return "";
        if (DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
            return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        return utc;
    }

    private async Task BackupOuAsync()
    {
        if (_currentSession == null)
        {
            MessageBox.Show("请先连接域控。");
            return;
        }

        if (string.IsNullOrWhiteSpace(BackupTargetOu))
        {
            MessageBox.Show("请填写目标 OU。");
            return;
        }

        if (Simulate)
        {
            AddUiLog("备份", BackupTargetOu, "演练模式拦截");
            _auditStore.Append("CreateBackup", BackupTargetOu, "演练模式拦截", _currentSession?.CurrentDc ?? "", true);
            MessageBox.Show("当前处于演练模式，备份操作已拦截。", "演练拦截");
            return;
        }

        try
        {
            var type = SelectedBackupMode != null && SelectedBackupMode.Contains("增量")
                ? BackupType.Incremental
                : BackupType.Full;

            var options = new BackupOptions
            {
                Type = type,
                TargetOu = BackupTargetOu.Trim(),
                Operator = Environment.UserName
            };

            var metadata = await BackupSvc.CreateBackupAsync(
                _currentSession,
                options,
                msg => SetStatusFromBackground(msg),
                default);

            AddUiLog("创建备份", metadata.FileName, $"成功，对象数 {metadata.ObjectCount}，类型 {metadata.BackupType}");
            _auditStore.Append("CreateBackup", metadata.FileName,
                $"成功，对象数 {metadata.ObjectCount}，类型 {metadata.BackupType}",
                _currentSession?.CurrentDc ?? "", false);

            RefreshBackups();
            MessageBox.Show($"备份完成：{metadata.FileName}\n对象数：{metadata.ObjectCount}", "备份成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddUiLog("创建备份", BackupTargetOu, $"失败: {ex.Message}");
            _auditStore.Append("CreateBackup", BackupTargetOu, $"失败: {ex.Message}",
                _currentSession?.CurrentDc ?? "", false);
            MessageBox.Show($"备份失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ValidateBackupAsync()
    {
        if (_currentSession == null) { MessageBox.Show("请先连接域控"); return; }
        if (SelectedBackupFile == null) { MessageBox.Show("请选择一个备份文件"); return; }

        StatusText = "正在解析备份文件...";
        BackupPreviewList.Clear();

        try
        {
            var snapshot = await LoadSnapshotForSelectedFileAsync();
            var compare = new BackupCompareService();
            var report = await compare.CompareAsync(
                _currentSession,
                snapshot,
                msg => SetStatusFromBackground(msg),
                default);

            foreach (var item in report.Items)
            {
                BackupPreviewList.Add(new BackupPreviewItem
                {
                    IsSelected = item.Status == "待新增" || item.Status == "墓碑复活" || item.Status == "有差异",
                    Name = item.Name,
                    ObjectClass = item.ObjectClass,
                    ActionStatus = item.Status,
                    DifferenceDetail = item.DifferenceDetail,
                    Dn = item.Dn,
                    SourceDn = item.SourceDn,
                    Guid = item.Guid,
                    SamAccountName = item.SamAccountName,
                    Status = item.Status,
                    TombstoneDn = item.TombstoneDn,
                    IsDeletedObject = item.IsDeletedObject,
                    DiffAttributes = item.DiffAttributes ?? new List<string>()
                });
            }

            BackupSummary = report.Summary;
            AddUiLog("验证备份", SelectedBackupFile.FileName, report.Summary);
            _auditStore.Append("VerifyBackup", SelectedBackupFile.FileName, report.Summary,
                _currentSession?.CurrentDc ?? "", false);
        }
        catch (Exception ex)
        {
            BackupSummary = $"验证失败: {ex.Message}";
            AddUiLog("验证备份", SelectedBackupFile.FileName, $"失败: {ex.Message}");
            _auditStore.Append("VerifyBackup", SelectedBackupFile.FileName, $"失败: {ex.Message}",
                _currentSession?.CurrentDc ?? "", false);
            MessageBox.Show($"验证失败: {ex.Message}");
        }
    }

    private async Task RestoreFromBackupAsync()
    {
        if (_currentSession == null || SelectedBackupFile == null)
        {
            MessageBox.Show("请先连接域控并选择备份文件。");
            return;
        }

        var selected = BackupPreviewList.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("请勾选要恢复的对象。");
            return;
        }

        var policy = BackupConflictPolicy.Overwrite;
        if (SelectedConflictPolicy != null)
        {
            if (SelectedConflictPolicy.Contains("跳过")) policy = BackupConflictPolicy.Skip;
            else if (SelectedConflictPolicy.Contains("重命名")) policy = BackupConflictPolicy.Rename;
        }

        var confirm = MessageBox.Show(
            $"即将恢复 {selected.Count} 个对象。\n冲突策略：{SelectedConflictPolicy}\n仅恢复差异属性：{(RestoreOnlyDifferences ? "是" : "否")}\n还原对象位置：{(RestoreObjectLocation ? "是" : "否")}\n演练模式：{(Simulate ? "是" : "否")}\n\n是否继续？",
            "确认恢复", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        StatusText = "正在执行恢复...";

        try
        {
            var snapshot = await LoadSnapshotForSelectedFileAsync();
            var options = new RestoreOptions
            {
                ConflictPolicy = policy,
                RestoreOnlyDifferences = RestoreOnlyDifferences,
                RestoreObjectLocation = RestoreObjectLocation,
                Simulate = Simulate,
                UseLdaps = _currentSession.Profile.UseLdaps,
                RestoreTargetOu = RestoreTargetOu ?? ""
            };

            var targets = selected.Select(t => new BackupCompareItem
            {
                SourceDn = t.SourceDn,
                Dn = t.Dn,
                Name = t.Name,
                ObjectClass = t.ObjectClass,
                Status = t.Status,
                DifferenceDetail = t.DifferenceDetail,
                DiffAttributes = t.DiffAttributes ?? new List<string>(),
                IsDeletedObject = t.IsDeletedObject,
                TombstoneDn = t.TombstoneDn,
                Guid = t.Guid,
                SamAccountName = t.SamAccountName
            }).ToList();

            var report = await RestoreSvc.RestoreAsync(
                _currentSession,
                snapshot,
                targets,
                options,
                SelectedBackupFile.BackupId ?? "",
                msg => SetStatusFromBackground(msg),
                default);

            BackupSummary = report.Summary;
            AddUiLog("恢复备份", SelectedBackupFile.FileName, report.Summary);
            _auditStore.Append("RestoreBackup", SelectedBackupFile.FileName, report.Summary,
                _currentSession?.CurrentDc ?? "", Simulate);

            RefreshBackups();
            MessageBox.Show(report.Summary, "恢复完成");
        }
        catch (Exception ex)
        {
            BackupSummary = $"恢复失败: {ex.Message}";
            AddUiLog("恢复备份", SelectedBackupFile.FileName, $"失败: {ex.Message}");
            _auditStore.Append("RestoreBackup", SelectedBackupFile.FileName, $"失败: {ex.Message}",
                _currentSession?.CurrentDc ?? "", Simulate);
            MessageBox.Show($"恢复失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task<List<Dictionary<string, string>>> LoadSnapshotForSelectedFileAsync()
    {
        if (SelectedBackupFile == null)
            throw new InvalidOperationException("未选择备份文件");

        if (SelectedBackupFile.Metadata != null)
            return await BackupSvc.LoadEffectiveSnapshotAsync(SelectedBackupFile.Metadata);

        if (string.IsNullOrWhiteSpace(SelectedBackupFile.FilePath) || !File.Exists(SelectedBackupFile.FilePath))
            throw new FileNotFoundException("备份文件不存在", SelectedBackupFile.FilePath);

        return await BackupSvc.LoadSnapshotFileAsync(SelectedBackupFile.FilePath);
    }

    private void SetStatusFromBackground(string message)
    {
        try
        {
            if (Application.Current?.Dispatcher != null)
                Application.Current.Dispatcher.Invoke(() => StatusText = message);
            else
                StatusText = message;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "更新后台任务状态文本失败");
        }
    }
}