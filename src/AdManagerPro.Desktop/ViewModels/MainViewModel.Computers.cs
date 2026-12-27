using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Utils;
using Microsoft.Win32;

namespace AdManagerPro.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<UiComputerRecord> Computers { get; } = new();
    public ObservableCollection<UiComputerRecord> InactiveComputers { get; } = new();
    public List<UiComputerRecord> SelectedComputersList { get; set; } = new();

    public ICommand SearchComputersCommand { get; private set; } = null!;
    public ICommand ExportComputersCommand { get; private set; } = null!;
    public ICommand DisableComputerCommand { get; private set; } = null!;
    public ICommand EnableComputerCommand { get; private set; } = null!;
    public ICommand BatchMoveComputersCommand { get; private set; } = null!;
    public ICommand ScanInactiveCommand { get; private set; } = null!;
    public ICommand CleanupInactiveCommand { get; private set; } = null!;

    private string _searchComputerKeyword = "*";
    public string SearchComputerKeyword { get => _searchComputerKeyword; set { _searchComputerKeyword = value; OnPropertyChanged(); } }

    private UiComputerRecord? _selectedComputer;
    public UiComputerRecord? SelectedComputer { get => _selectedComputer; set { _selectedComputer = value; OnPropertyChanged(); } }

    private string _computerTargetOu = "OU=Computers,DC=iauto,DC=com";
    public string ComputerTargetOu { get => _computerTargetOu; set { _computerTargetOu = value; OnPropertyChanged(); } }

    private string _inactiveDays = "90";
    public string InactiveDays { get => _inactiveDays; set { _inactiveDays = value; OnPropertyChanged(); } }

    private string _quarantineOu = "OU=DisabledComputers,DC=iauto,DC=com";
    public string QuarantineOu { get => _quarantineOu; set { _quarantineOu = value; OnPropertyChanged(); } }

    private void InitComputerCommands()
    {
        SearchComputersCommand = new RelayCommand(async _ => await SearchComputersAsync());
        ExportComputersCommand = new RelayCommand(_ => ExportComputers());
        DisableComputerCommand = new RelayCommand(async _ => await DisableComputerAsync());
        EnableComputerCommand = new RelayCommand(async _ => await EnableComputerAsync());
        BatchMoveComputersCommand = new RelayCommand(async _ => await BatchMoveComputersAsync());
        ScanInactiveCommand = new RelayCommand(async _ => await ScanInactiveAsync());
        CleanupInactiveCommand = new RelayCommand(async _ => await CleanupInactiveAsync());
    }

    private async Task SearchComputersAsync()
    {
        if (_currentSession == null) return;
        Computers.Clear();
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(
                    _currentSession.Profile.EffectiveBaseDn,
                    $"(&(objectClass=computer)(name={LdapFilter.Escape(SearchComputerKeyword)}*))",
                    SearchScope.Subtree,
                    "distinguishedName", "name", "operatingSystem", "userAccountControl", "lastLogonTimestamp");
                req.Controls.Add(new PageResultRequestControl(1000));

                while (true)
                {
                    var resp = (SearchResponse)conn.SendRequest(req);
                    foreach (SearchResultEntry entry in resp.Entries)
                    {
                        var uac = entry.Attributes["userAccountControl"]?[0]?.ToString();
                        Computers.Add(new UiComputerRecord
                        {
                            Dn = entry.DistinguishedName,
                            Name = entry.Attributes["name"]?[0]?.ToString() ?? "",
                            Os = entry.Attributes["operatingSystem"]?[0]?.ToString() ?? "",
                            Status = (uac != null && (int.Parse(uac) & 0x2) == 0) ? "正常" : "已禁用",
                            LastLogon = ParseFileTime(entry.Attributes["lastLogonTimestamp"]?[0]?.ToString())
                        });
                    }
                    var page = (PageResultResponseControl?)resp.Controls.Cast<DirectoryControl>().FirstOrDefault(c => c is PageResultResponseControl);
                    if (page == null || page.Cookie.Length == 0) break;
                    req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                }
                return true;
            }, default);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "查询计算机失败");
        }
    }

    private void ExportComputers()
    {
        if (Computers.Count == 0) return;
        var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "Computers.csv" };
        if (dialog.ShowDialog() == true)
        {
            using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8);
            sw.WriteLine("计算机名,系统,DN");
            foreach (var c in Computers)
                sw.WriteLine($"{c.Name},{c.Os},{c.Dn}");
        }
    }

    private async Task DisableComputerAsync()
    {
        if (SelectedComputer == null || _currentSession == null) return;

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(_currentSession.Profile.Id, "DisableComputer", SelectedComputer.Dn, new()),
            default);

        if (res.Success && !res.Simulated)
        {
            SelectedComputer.Status = "已禁用";
            AddUiLog("禁用计算机", SelectedComputer.Name, "成功");
        }
        else if (res.Simulated)
        {
            AddUiLog("禁用计算机", SelectedComputer.Name, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("禁用计算机", SelectedComputer.Name, $"失败: {res.Message}");
            MessageBox.Show($"禁用失败: {res.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        StatusText = res.Message;
    }

    private async Task EnableComputerAsync()
    {
        if (SelectedComputer == null || _currentSession == null) return;

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(_currentSession.Profile.Id, "EnableComputer", SelectedComputer.Dn, new()),
            default);

        if (res.Success && !res.Simulated)
        {
            SelectedComputer.Status = "正常";
            AddUiLog("启用计算机", SelectedComputer.Name, "成功");
        }
        else if (res.Simulated)
        {
            AddUiLog("启用计算机", SelectedComputer.Name, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("启用计算机", SelectedComputer.Name, $"失败: {res.Message}");
            MessageBox.Show($"启用失败: {res.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        StatusText = res.Message;
    }
    private async Task BatchMoveComputersAsync()
    {
        if (SelectedComputersList.Count == 0 || _currentSession == null)
        {
            MessageBox.Show("请先选中计算机。");
            return;
        }

        var list = SelectedComputersList.ToList();
        BeginBatch(list.Count);
        _orchestrator.Simulate = Simulate;

        foreach (var comp in list)
        {
            if (ShouldCancelBatch()) break;
            var res = await _orchestrator.ExecuteAsync(
                _currentSession.Profile,
                new OperationRequest(
                    _currentSession.Profile.Id,
                    "MoveComputer",
                    comp.Dn,
                    new() { ["TargetOu"] = ComputerTargetOu }),
                default);
            bool ok = res.Success && !res.Simulated;
            if (!ok && !res.Simulated) AddUiLog("移动计算机", comp.Name, $"失败: {res.Message}");
            RecordBatchItem(ok, comp.Name, res.Message, comp.Name);
        }

        var result = _lastBatchResult!;
        EndBatch();
        StatusText = $"移动完成：{result.ToSummary()}";
        AddUiLog("批量移动计算机", ComputerTargetOu, result.ToSummary());
        _ = SearchComputersAsync();
    }

    private async Task ScanInactiveAsync()
    {
        if (_currentSession == null) return;
        InactiveComputers.Clear();
        if (!int.TryParse(InactiveDays, out int days)) days = 90;
        var cutoff = DateTime.UtcNow.AddDays(-days).ToFileTime();
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(
                    _currentSession.Profile.EffectiveBaseDn,
                    $"(&(objectClass=computer)(lastLogonTimestamp<={cutoff}))",
                    SearchScope.Subtree,
                    "distinguishedName", "name", "userAccountControl", "lastLogonTimestamp");
                req.Controls.Add(new PageResultRequestControl(1000));

                while (true)
                {
                    var resp = (SearchResponse)conn.SendRequest(req);
                    foreach (SearchResultEntry entry in resp.Entries)
                    {
                        var uac = entry.Attributes["userAccountControl"]?[0]?.ToString();
                        InactiveComputers.Add(new UiComputerRecord
                        {
                            Dn = entry.DistinguishedName,
                            Name = entry.Attributes["name"]?[0]?.ToString() ?? "",
                            Status = (uac != null && (int.Parse(uac) & 0x2) == 0) ? "正常" : "已禁用",
                            LastLogon = ParseFileTime(entry.Attributes["lastLogonTimestamp"]?[0]?.ToString())
                        });
                    }
                    var page = (PageResultResponseControl?)resp.Controls.Cast<DirectoryControl>().FirstOrDefault(c => c is PageResultResponseControl);
                    if (page == null || page.Cookie.Length == 0) break;
                    req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                }
                return true;
            }, default);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "扫描不活跃计算机失败");
        }
    }

    private async Task CleanupInactiveAsync()
    {
        if (InactiveComputers.Count == 0 || _currentSession == null) return;

        var list = InactiveComputers.ToList();
        BeginBatch(list.Count);
        _orchestrator.Simulate = Simulate;

        foreach (var pc in list)
        {
            if (ShouldCancelBatch()) break;
            var res = await _orchestrator.ExecuteAsync(
                _currentSession.Profile,
                new OperationRequest(
                    _currentSession.Profile.Id,
                    "CleanupInactiveComputer",
                    pc.Dn,
                    new() { ["QuarantineOu"] = QuarantineOu }),
                default);
            bool ok = res.Success && !res.Simulated;
            if (ok) InactiveComputers.Remove(pc);
            else if (!res.Simulated) AddUiLog("清理僵尸计算机", pc.Name, $"失败: {res.Message}");
            RecordBatchItem(ok, pc.Name, res.Message, pc.Name);
        }

        var result = _lastBatchResult!;
        EndBatch();
        StatusText = $"清理完成：{result.ToSummary()}";
        AddUiLog("批量清理僵尸计算机", QuarantineOu, result.ToSummary());
    }
}