using System;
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

public sealed partial class MainViewModel
{
    public ObservableCollection<ComplianceCheckItem> ComplianceResults { get; } = new();
    public ObservableCollection<AuditLogRecord> AuditHistory { get; } = new();

    public ICommand RefreshAuditHistoryCommand { get; private set; } = null!;
    public ICommand RunComplianceCheckCommand { get; private set; } = null!;
    public ICommand ExportComplianceReportCommand { get; private set; } = null!;

    private void InitComplianceCommands()
    {
        RefreshAuditHistoryCommand = new RelayCommand(_ => RefreshAuditHistory());
        RunComplianceCheckCommand = new RelayCommand(async _ => await RunComplianceCheckAsync());
        ExportComplianceReportCommand = new RelayCommand(_ => ExportComplianceReport());
    }

    private void RefreshAuditHistory()
    {
        AuditHistory.Clear();
        try { foreach (var r in _auditStore.QueryRecent(30, 500)) AuditHistory.Add(r); } catch { }
        StatusText = $"已加载最近 30 天审计日志，共 {AuditHistory.Count} 条。";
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