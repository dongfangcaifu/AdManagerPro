using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AdManagerPro.Core.Operations;
using Microsoft.Win32;

namespace AdManagerPro.Desktop.ViewModels;

public class ApprovalDaysOption
{
    public string Label { get; set; } = "";
    public int Days { get; set; }
}

public class ApprovalStatusOption
{
    public string Label { get; set; } = "";
    public ApprovalStatus? Status { get; set; }
}

public sealed partial class MainViewModel
{
    public ObservableCollection<ApprovalRequest> PendingApprovals { get; } = new();

    public List<ApprovalDaysOption> ApprovalDaysFilterOptions { get; } = new()
    {
        new() { Label = "全部时间", Days = 0 },
        new() { Label = "近 7 天", Days = 7 },
        new() { Label = "近 30 天", Days = 30 }
    };

    public List<ApprovalStatusOption> ApprovalStatusFilterOptions { get; } = new()
    {
        new() { Label = "全部状态", Status = null },
        new() { Label = "待审批", Status = ApprovalStatus.Pending },
        new() { Label = "已执行", Status = ApprovalStatus.Executed },
        new() { Label = "失败", Status = ApprovalStatus.Failed },
        new() { Label = "已拒绝", Status = ApprovalStatus.Rejected }
    };

    public ObservableCollection<string> ApprovalOperationOptions { get; } = new();
    public ObservableCollection<string> ApprovalRequestedByOptions { get; } = new();

    public ICommand LoadPendingApprovalsCommand { get; private set; } = null!;
    public ICommand ApplyApprovalFilterCommand { get; private set; } = null!;
    public ICommand ApproveRequestCommand { get; private set; } = null!;
    public ICommand RejectRequestCommand { get; private set; } = null!;
    public ICommand ApproveAllCommand { get; private set; } = null!;
    public ICommand RejectAllCommand { get; private set; } = null!;
    public ICommand ShowApprovalDetailCommand { get; private set; } = null!;
    public ICommand ExportApprovalsCommand { get; private set; } = null!;
    public ICommand FirstApprovalPageCommand { get; private set; } = null!;
    public ICommand PreviousApprovalPageCommand { get; private set; } = null!;
    public ICommand NextApprovalPageCommand { get; private set; } = null!;
    public ICommand LastApprovalPageCommand { get; private set; } = null!;

    private ApprovalRequest? _selectedApproval;
    public ApprovalRequest? SelectedApproval
    {
        get => _selectedApproval;
        set { _selectedApproval = value; OnPropertyChanged(); }
    }

    private int _approvalStatusFilterIndex = 0;
    public int ApprovalStatusFilterIndex
    {
        get => _approvalStatusFilterIndex;
        set
        {
            _approvalStatusFilterIndex = value;
            OnPropertyChanged();
            _approvalPageIndex = 0;
            _ = RefreshApprovalsAsync();
        }
    }

    private int _approvalDaysFilter = 0;
    public int ApprovalDaysFilter
    {
        get => _approvalDaysFilter;
        set
        {
            _approvalDaysFilter = value;
            OnPropertyChanged();
            _approvalPageIndex = 0;
            _ = RefreshApprovalsAsync();
        }
    }

    private string _approvalOperationFilter = "";
    public string ApprovalOperationFilter
    {
        get => _approvalOperationFilter;
        set { _approvalOperationFilter = value; OnPropertyChanged(); }
    }

    private string _approvalRequestedByFilter = "";
    public string ApprovalRequestedByFilter
    {
        get => _approvalRequestedByFilter;
        set { _approvalRequestedByFilter = value; OnPropertyChanged(); }
    }

    private int _approvalPageIndex;
    public int ApprovalPageIndex
    {
        get => _approvalPageIndex;
        set
        {
            _approvalPageIndex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ApprovalPageInfo));
        }
    }

    private int _approvalPageSize = 50;
    public int ApprovalPageSize
    {
        get => _approvalPageSize;
        set
        {
            _approvalPageSize = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ApprovalPageInfo));
        }
    }

    private int _approvalTotalCount;
    public int ApprovalTotalCount
    {
        get => _approvalTotalCount;
        set
        {
            _approvalTotalCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ApprovalPageInfo));
        }
    }

    public string ApprovalPageInfo
    {
        get
        {
            if (_approvalTotalCount == 0) return "共 0 条";
            var totalPages = (_approvalTotalCount + _approvalPageSize - 1) / _approvalPageSize;
            return $"第 {_approvalPageIndex + 1} / {totalPages} 页，共 {_approvalTotalCount} 条";
        }
    }

    public bool IsApprovalRequired
    {
        get => _orchestrator.RequireApproval;
        set
        {
            _orchestrator.RequireApproval = value;
            try
            {
                _approvalStore.SetRequireApproval(value);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "保存审批开关失败 value={Value}", value);
            }
            OnPropertyChanged();
            StatusText = value
                ? "审批门禁已启用：写操作将提交为待审批"
                : "审批门禁已禁用：写操作直接执行";
        }
    }

    private static readonly HashSet<string> SensitiveParameterKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "NewPassword", "Pwd", "Password", "EncryptedPassword"
    };

    private void InitApprovalCommands()
    {
        try
        {
            _orchestrator.RequireApproval = _approvalStore.GetRequireApproval();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "读取审批开关失败，按默认值处理");
        }

        LoadPendingApprovalsCommand = new RelayCommand(async _ => await RefreshApprovalsAsync());
        ApplyApprovalFilterCommand = new RelayCommand(async _ =>
        {
            _approvalPageIndex = 0;
            await RefreshApprovalsAsync();
        });
        ApproveRequestCommand = new RelayCommand(async _ => await ApproveSelectedAsync());
        RejectRequestCommand = new RelayCommand(async _ => await RejectSelectedAsync());
        ApproveAllCommand = new RelayCommand(async _ => await ApproveAllPendingAsync());
        RejectAllCommand = new RelayCommand(async _ => await RejectAllPendingAsync());
        ShowApprovalDetailCommand = new RelayCommand(_ => ShowApprovalDetail());
        ExportApprovalsCommand = new RelayCommand(_ => ExportApprovals());
        FirstApprovalPageCommand = new RelayCommand(async _ => { _approvalPageIndex = 0; await RefreshApprovalsAsync(); });
        PreviousApprovalPageCommand = new RelayCommand(async _ => { if (_approvalPageIndex > 0) { _approvalPageIndex--; await RefreshApprovalsAsync(); } });
        NextApprovalPageCommand = new RelayCommand(async _ => { if ((_approvalPageIndex + 1) * _approvalPageSize < _approvalTotalCount) { _approvalPageIndex++; await RefreshApprovalsAsync(); } });
        LastApprovalPageCommand = new RelayCommand(async _ =>
        {
            if (_approvalTotalCount == 0) return;
            var last = (_approvalTotalCount + _approvalPageSize - 1) / _approvalPageSize - 1;
            _approvalPageIndex = last;
            await RefreshApprovalsAsync();
        });
    }

    private async Task RefreshApprovalsAsync()
    {
        PendingApprovals.Clear();
        RefreshFilterOptions();
        try
        {
            ApprovalStatus? status = null;
            if (_approvalStatusFilterIndex >= 0 && _approvalStatusFilterIndex < ApprovalStatusFilterOptions.Count)
                status = ApprovalStatusFilterOptions[_approvalStatusFilterIndex].Status;

            DateTime? since = _approvalDaysFilter > 0 ? DateTime.Now.AddDays(-_approvalDaysFilter) : null;
            string? opFilter = string.IsNullOrWhiteSpace(_approvalOperationFilter) ? null : _approvalOperationFilter.Trim();
            string? userFilter = string.IsNullOrWhiteSpace(_approvalRequestedByFilter) ? null : _approvalRequestedByFilter.Trim();

            var result = _approvalService.Query(status, opFilter, userFilter, since, _approvalPageIndex, _approvalPageSize);

            foreach (var r in result.Items) PendingApprovals.Add(r);
            ApprovalTotalCount = result.TotalCount;

            if (ApprovalTotalCount == 0) _approvalPageIndex = 0;
            else
            {
                var maxPage = (ApprovalTotalCount + _approvalPageSize - 1) / _approvalPageSize - 1;
                if (_approvalPageIndex > maxPage) { _approvalPageIndex = maxPage; }
            }
            OnPropertyChanged(nameof(ApprovalPageInfo));
            StatusText = $"审批列表：{PendingApprovals.Count} / {ApprovalTotalCount} 条";
        }
        catch (Exception ex)
        {
            StatusText = $"加载审批失败: {ex.Message}";
        }
        await Task.CompletedTask;
    }

    private void RefreshFilterOptions()
    {
        try
        {
            var ops = _approvalService.GetDistinctOperationNames();
            var users = _approvalService.GetDistinctRequestedBy();
            ApprovalOperationOptions.Clear();
            foreach (var o in ops) ApprovalOperationOptions.Add(o);
            ApprovalRequestedByOptions.Clear();
            foreach (var u in users) ApprovalRequestedByOptions.Add(u);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "加载审批筛选项失败");
        }
    }

    private async Task ApproveSelectedAsync()
    {
        if (SelectedApproval == null) { MessageBox.Show("请先选中一条审批记录。"); return; }
        try
        {
            var result = await _approvalService.ApproveAsync(SelectedApproval.Id, Environment.UserName, default);
            AddLog("审批通过", $"{result.OperationName} -> {result.TargetDn}", result.ResultMessage ?? "");
            await RefreshApprovalsAsync();
            MessageBox.Show(result.ResultMessage ?? "已执行", "审批结果");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"审批失败: {ex.Message}", "错误");
        }
    }

    private async Task RejectSelectedAsync()
    {
        if (SelectedApproval == null) { MessageBox.Show("请先选中一条审批记录。"); return; }
        try
        {
            _approvalService.Reject(SelectedApproval.Id, Environment.UserName, "管理员拒绝");
            AddLog("审批拒绝", $"{SelectedApproval.OperationName} -> {SelectedApproval.TargetDn}", "已拒绝");
            await RefreshApprovalsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"拒绝失败: {ex.Message}", "错误");
        }
    }

    private async Task ApproveAllPendingAsync()
    {
        var pending = _approvalService.GetPending();
        if (pending.Count == 0) { MessageBox.Show("没有待审批的请求。"); return; }

        var confirm = MessageBox.Show(
            $"将按顺序批准并执行所有 {pending.Count} 条待审批请求，是否继续？\n\n注意：每条操作都会真实下发到 AD。",
            "批量批准", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        BeginBatch(pending.Count);
        foreach (var ar in pending)
        {
            if (ShouldCancelBatch()) break;
            try
            {
                var result = await _approvalService.ApproveAsync(ar.Id, Environment.UserName, default);
                bool ok = result.Status == ApprovalStatus.Executed;
                RecordBatchItem(ok, $"{ar.OperationName} -> {ar.TargetDn}", result.ResultMessage ?? "", ar.TargetDn);
            }
            catch (Exception ex)
            {
                AddLog("审批通过", $"{ar.OperationName} -> {ar.TargetDn}", $"失败: {ex.Message}");
                RecordBatchItem(false, $"{ar.OperationName} -> {ar.TargetDn}", ex.Message, ar.TargetDn);
            }
        }

        var br = _lastBatchResult!;
        EndBatch();
        AddLog("批量审批", "全部待审批", br.ToSummary());
        await RefreshApprovalsAsync();
        MessageBox.Show($"批量审批完成：{br.ToSummary()}");
    }

    private async Task RejectAllPendingAsync()
    {
        var pending = _approvalService.GetPending();
        if (pending.Count == 0) { MessageBox.Show("没有待审批的请求。"); return; }

        var confirm = MessageBox.Show(
            $"将拒绝所有 {pending.Count} 条待审批请求，是否继续？",
            "批量拒绝", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        BeginBatch(pending.Count);
        foreach (var ar in pending)
        {
            if (ShouldCancelBatch()) break;
            try
            {
                _approvalService.Reject(ar.Id, Environment.UserName, "批量拒绝");
                RecordBatchItem(true, ar.OperationName, "已拒绝", ar.TargetDn);
            }
            catch (Exception ex)
            {
                AddLog("批量拒绝", ar.Id.Substring(0, 8), $"失败: {ex.Message}");
                RecordBatchItem(false, ar.OperationName, ex.Message, ar.TargetDn);
            }
        }

        var br = _lastBatchResult!;
        EndBatch();
        AddLog("批量拒绝", "全部待审批", br.ToSummary());
        await RefreshApprovalsAsync();
        MessageBox.Show($"批量拒绝完成：{br.ToSummary()}");
    }

    private void ShowApprovalDetail()
    {
        if (SelectedApproval == null) { MessageBox.Show("请先选中一条审批记录。"); return; }
        var ar = SelectedApproval;
        var paramsText = FormatParameters(ar.Parameters);
        var detail =
            $"审批 ID: {ar.Id}\n" +
            $"操作: {ar.OperationName}\n" +
            $"目标 DN: {ar.TargetDn}\n" +
            $"状态: {ar.Status}\n" +
            $"申请人: {ar.RequestedBy}\n" +
            $"申请时间: {ar.RequestedAt:yyyy-MM-dd HH:mm:ss}\n" +
            $"演练模式: {(ar.Simulate ? "是" : "否")}\n" +
            $"审批人: {ar.ApprovedBy ?? "(未审批)"}\n" +
            $"审批时间: {(ar.ApprovedAt.HasValue ? ar.ApprovedAt.Value.ToString("yyyy-MM-dd HH:mm:ss") : "(未审批)")}\n" +
            $"结果: {ar.ResultMessage ?? "(无)"}\n" +
            $"\n参数（敏感字段脱敏）:\n{paramsText}";

        var textBlock = new TextBlock
        {
            Text = detail,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12
        };
        var scrollViewer = new ScrollViewer
        {
            Margin = new Thickness(12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = textBlock
        };
        var win = new Window
        {
            Title = "审批详情",
            Width = 640,
            Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow,
            Content = scrollViewer
        };
        win.ShowDialog();
    }

    private void ExportApprovals()
    {
        var list = _approvalService.GetAll();
        if (list.Count == 0) { MessageBox.Show("没有审批记录可导出。"); return; }

        var dialog = new SaveFileDialog
        {
            Filter = "CSV|*.csv",
            FileName = $"Approvals_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8);
            sw.WriteLine("ID,状态,操作,目标DN,申请人,申请时间,审批人,审批时间,结果,演练");
            foreach (var a in list)
            {
                sw.WriteLine(string.Join(",", new[]
                {
                    a.Id,
                    a.Status.ToString(),
                    a.OperationName,
                    EscapeCsv(a.TargetDn),
                    EscapeCsv(a.RequestedBy),
                    a.RequestedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    EscapeCsv(a.ApprovedBy ?? ""),
                    a.ApprovedAt.HasValue ? a.ApprovedAt.Value.ToString("yyyy-MM-dd HH:mm:ss") : "",
                    EscapeCsv(a.ResultMessage ?? ""),
                    a.Simulate ? "是" : "否"
                }));
            }
            AddLog("导出审批历史", dialog.FileName, $"共 {list.Count} 条");
            MessageBox.Show($"已导出 {list.Count} 条审批记录。");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败: {ex.Message}", "错误");
        }
    }

    private static string EscapeCsv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    private static string FormatParameters(Dictionary<string, string> parameters)
    {
        if (parameters == null || parameters.Count == 0) return "  (无参数)";
        return string.Join("\n", parameters.Select(kv =>
            $"  {kv.Key} = {(SensitiveParameterKeys.Contains(kv.Key) ? "***" : kv.Value)}"));
    }
}