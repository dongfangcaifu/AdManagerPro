using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Compliance;
using Microsoft.Win32;

namespace AdManagerPro.Desktop.ViewModels;

public class AuditDaysOption
{
    public string Label { get; set; } = "";
    public int Days { get; set; }
}

public sealed partial class MainViewModel
{
    public ObservableCollection<ComplianceCheckItem> ComplianceResults { get; } = new();
    public ObservableCollection<AuditLogRecord> AuditHistory { get; } = new();

    public List<AuditDaysOption> AuditDaysFilterOptions { get; } = new()
    {
        new() { Label = "全部时间", Days = 0 },
        new() { Label = "近 7 天", Days = 7 },
        new() { Label = "近 30 天", Days = 30 }
    };

    public ICommand RefreshAuditHistoryCommand { get; private set; } = null!;
    public ICommand ApplyAuditFilterCommand { get; private set; } = null!;
    public ICommand FirstAuditPageCommand { get; private set; } = null!;
    public ICommand PreviousAuditPageCommand { get; private set; } = null!;
    public ICommand NextAuditPageCommand { get; private set; } = null!;
    public ICommand LastAuditPageCommand { get; private set; } = null!;
    public ICommand ExportAuditHistoryCommand { get; private set; } = null!;
    public ICommand RunComplianceCheckCommand { get; private set; } = null!;
    public ICommand ExportComplianceReportCommand { get; private set; } = null!;
    public ICommand BackupDatabaseCommand { get; private set; } = null!;
    public ICommand ArchiveAuditLogsCommand { get; private set; } = null!;

    private int _auditDaysFilter = 30;
    public int AuditDaysFilter
    {
        get => _auditDaysFilter;
        set
        {
            _auditDaysFilter = value;
            OnPropertyChanged();
            _auditPageIndex = 0;
            RefreshAuditHistory();
        }
    }

    private string _auditOperationFilter = "";
    public string AuditOperationFilter
    {
        get => _auditOperationFilter;
        set { _auditOperationFilter = value ?? ""; OnPropertyChanged(); }
    }

    private string _auditOperatorFilter = "";
    public string AuditOperatorFilter
    {
        get => _auditOperatorFilter;
        set { _auditOperatorFilter = value ?? ""; OnPropertyChanged(); }
    }

    private string _auditResultFilter = "";
    public string AuditResultFilter
    {
        get => _auditResultFilter;
        set { _auditResultFilter = value ?? ""; OnPropertyChanged(); }
    }

    private int _auditPageIndex;
    public int AuditPageIndex
    {
        get => _auditPageIndex;
        set
        {
            _auditPageIndex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AuditPageInfo));
        }
    }

    private int _auditPageSize = 50;
    public int AuditPageSize
    {
        get => _auditPageSize;
        set
        {
            _auditPageSize = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AuditPageInfo));
        }
    }

    private int _auditTotalCount;
    public int AuditTotalCount
    {
        get => _auditTotalCount;
        set
        {
            _auditTotalCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AuditPageInfo));
        }
    }

    public string AuditPageInfo
    {
        get
        {
            if (_auditTotalCount == 0) return "共 0 条";
            var totalPages = (_auditTotalCount + _auditPageSize - 1) / _auditPageSize;
            return $"第 {_auditPageIndex + 1} / {totalPages} 页，共 {_auditTotalCount} 条";
        }
    }

    private void InitComplianceCommands()
    {
        RefreshAuditHistoryCommand = new RelayCommand(_ => RefreshAuditHistory());
        ApplyAuditFilterCommand = new RelayCommand(_ =>
        {
            _auditPageIndex = 0;
            RefreshAuditHistory();
        });
        FirstAuditPageCommand = new RelayCommand(_ =>
        {
            _auditPageIndex = 0;
            RefreshAuditHistory();
        });
        PreviousAuditPageCommand = new RelayCommand(_ =>
        {
            if (_auditPageIndex > 0)
            {
                _auditPageIndex--;
                RefreshAuditHistory();
            }
        });
        NextAuditPageCommand = new RelayCommand(_ =>
        {
            if ((_auditPageIndex + 1) * _auditPageSize < _auditTotalCount)
            {
                _auditPageIndex++;
                RefreshAuditHistory();
            }
        });
        LastAuditPageCommand = new RelayCommand(_ =>
        {
            if (_auditTotalCount == 0) return;
            _auditPageIndex = (_auditTotalCount + _auditPageSize - 1) / _auditPageSize - 1;
            RefreshAuditHistory();
        });
        ExportAuditHistoryCommand = new RelayCommand(_ => ExportAuditHistory());
        RunComplianceCheckCommand = new RelayCommand(async _ => await RunComplianceCheckAsync());
        ExportComplianceReportCommand = new RelayCommand(_ => ExportComplianceReport());
        BackupDatabaseCommand = new RelayCommand(_ => BackupDatabase());
        ArchiveAuditLogsCommand = new RelayCommand(_ => ArchiveAuditLogs());
    }

    private void RefreshAuditHistory()
    {
        AuditHistory.Clear();
        try
        {
            DateTime? since = _auditDaysFilter > 0 ? DateTime.Now.AddDays(-_auditDaysFilter) : null;
            var result = _auditStore.Query(
                _auditOperationFilter,
                _auditOperatorFilter,
                _auditResultFilter,
                since,
                _auditPageIndex,
                _auditPageSize);

            foreach (var r in result.Items) AuditHistory.Add(r);
            AuditTotalCount = result.TotalCount;

            if (AuditTotalCount == 0)
            {
                _auditPageIndex = 0;
            }
            else
            {
                var maxPage = (AuditTotalCount + _auditPageSize - 1) / _auditPageSize - 1;
                if (_auditPageIndex > maxPage) _auditPageIndex = maxPage;
            }

            OnPropertyChanged(nameof(AuditPageInfo));
            StatusText = $"审计日志：{AuditHistory.Count} / {AuditTotalCount} 条";
        }
        catch (Exception ex)
        {
            StatusText = $"加载审计日志失败: {ex.Message}";
        }
    }

    private void ExportAuditHistory()
    {
        try
        {
            DateTime? since = _auditDaysFilter > 0 ? DateTime.Now.AddDays(-_auditDaysFilter) : null;
            var result = _auditStore.Query(
                _auditOperationFilter,
                _auditOperatorFilter,
                _auditResultFilter,
                since,
                pageIndex: 0,
                pageSize: 100000);

            var list = result.Items;
            if (list.Count == 0)
            {
                MessageBox.Show("没有审计记录可导出。");
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "CSV|*.csv",
                FileName = $"AuditHistory_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (dialog.ShowDialog() != true) return;

            using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8);
            sw.WriteLine("时间,操作员,操作,目标,结果,DC,演练");
            foreach (var a in list)
            {
                sw.WriteLine(string.Join(",", new[]
                {
                    EscapeAuditCsv(a.Timestamp),
                    EscapeAuditCsv(a.Operator),
                    EscapeAuditCsv(a.Operation),
                    EscapeAuditCsv(a.Target),
                    EscapeAuditCsv(a.Result),
                    EscapeAuditCsv(a.Dc),
                    a.Simulated ? "是" : "否"
                }));
            }

            AddLog("导出审计历史", dialog.FileName, $"共 {list.Count} 条");
            MessageBox.Show($"已导出 {list.Count} 条审计记录。");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败: {ex.Message}", "错误");
        }
    }

    private static string EscapeAuditCsv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    private void BackupDatabase()
    {
        try
        {
            var dest = AdManagerPro.Core.Audit.DbBackupService.Backup(_dbPath);
            AddLog("数据库备份", dest, "成功");
            MessageBox.Show($"数据库已备份至：\n{dest}", "备份完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddLog("数据库备份", _dbPath, $"失败: {ex.Message}");
            MessageBox.Show($"备份失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ArchiveAuditLogs()
    {
        var input = Microsoft.VisualBasic.Interaction.InputBox(
            "归档并清理多少天之前的审计日志？\n（归档为 CSV 后从 SQLite 删除，至少保留 1 天）",
            "归档清理审计日志", "90");
        if (string.IsNullOrWhiteSpace(input)) return;
        if (!int.TryParse(input, out var days) || days < 1)
        {
            MessageBox.Show("请输入 >= 1 的整数天数。");
            return;
        }

        try
        {
            var svc = new AdManagerPro.Core.Audit.AuditMaintenanceService(_auditStore);
            var (file, archived, deleted) = svc.ArchiveAndCleanup(days);
            if (archived == 0)
            {
                MessageBox.Show("没有符合条件的旧审计记录。");
                return;
            }
            AddLog("归档审计日志", file, $"归档 {archived}，清理 {deleted}");
            MessageBox.Show($"已归档 {archived} 条到：\n{file}\n\n已从 SQLite 清理 {deleted} 条。", "归档完成");
            RefreshAuditHistory();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"归档失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RunComplianceCheckAsync()
    {
        if (_currentSession == null) { MessageBox.Show("请先连接"); return; }
        StatusText = "正在执行合规检查...";
        try
        {
            ComplianceResults.Clear();
            var results = await _complianceService.RunAllChecksAsync(_currentSession.Profile, default);
            foreach (var item in results) ComplianceResults.Add(item);
            StatusText = $"合规检查完成，共 {results.Count} 项";
        }
        catch (Exception ex) { StatusText = $"检查失败: {ex.Message}"; }
    }

    private void ExportComplianceReport()
    {
        if (ComplianceResults.Count == 0) { MessageBox.Show("请先执行合规检查"); return; }
        var html = ComplianceService.GenerateHtmlReport(ComplianceResults.ToList(), _dbPath);
        var dialog = new SaveFileDialog { Filter = "HTML文件|*.html", FileName = $"Compliance_Report_{DateTime.Now:yyyyMMdd}.html" };
        if (dialog.ShowDialog() == true)
        {
            File.WriteAllText(dialog.FileName, html, Encoding.UTF8);
            StatusText = $"合规报告已导出至 {dialog.FileName}";
        }
    }
}