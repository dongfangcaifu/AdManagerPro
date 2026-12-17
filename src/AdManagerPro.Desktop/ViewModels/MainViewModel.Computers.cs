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
        BatchMoveComputersCommand = new RelayCommand(async _ => await BatchMoveComputersAsync());
        ScanInactiveCommand = new RelayCommand(async _ => await ScanInactiveAsync());
        CleanupInactiveCommand = new RelayCommand(async _ => await CleanupInactiveAsync());
    }

    private async Task SearchComputersAsync() { if (_currentSession == null) return; Computers.Clear(); try { await _currentSession.ExecuteAsync(conn => { var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(&(objectClass=computer)(name={SearchComputerKeyword}*))", SearchScope.Subtree, "distinguishedName", "name", "operatingSystem", "userAccountControl", "lastLogonTimestamp"); var resp = (SearchResponse)conn.SendRequest(req); foreach (SearchResultEntry entry in resp.Entries) { var uac = entry.Attributes["userAccountControl"]?[0]?.ToString(); Computers.Add(new UiComputerRecord { Dn = entry.DistinguishedName, Name = entry.Attributes["name"]?[0]?.ToString() ?? "", Os = entry.Attributes["operatingSystem"]?[0]?.ToString() ?? "", Status = (uac != null && (int.Parse(uac) & 0x2) == 0) ? "正常" : "已禁用", LastLogon = ParseFileTime(entry.Attributes["lastLogonTimestamp"]?[0]?.ToString()) }); } return true; }, default); } catch { } }
    private void ExportComputers() { if (Computers.Count == 0) return; var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "Computers.csv" }; if (dialog.ShowDialog() == true) { using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8); sw.WriteLine("计算机名,系统,DN"); foreach (var c in Computers) sw.WriteLine($"{c.Name},{c.Os},{c.Dn}"); } }
    private async Task DisableComputerAsync() { if (SelectedComputer == null || _currentSession == null || Simulate) return; try { await _currentSession.ExecuteAsync(conn => { var mod = new DirectoryAttributeModification { Name = "userAccountControl", Operation = DirectoryAttributeOperation.Replace }; mod.Add("4098"); conn.SendRequest(new ModifyRequest(SelectedComputer.Dn, mod)); return true; }, default); SelectedComputer.Status = "已禁用"; } catch { } }
    private async Task BatchMoveComputersAsync() { if (SelectedComputersList.Count == 0 || _currentSession == null || Simulate) return; int success = 0; foreach (var comp in SelectedComputersList.ToList()) { try { await _currentSession.ExecuteAsync(conn => { conn.SendRequest(new ModifyDNRequest(comp.Dn, ComputerTargetOu, comp.Dn.Split(',')[0]) { DeleteOldRdn = true }); return true; }, default); success++; } catch { } } StatusText = $"移动完成 {success} 台"; _ = SearchComputersAsync(); }
    private async Task ScanInactiveAsync() { if (_currentSession == null) return; InactiveComputers.Clear(); if (!int.TryParse(InactiveDays, out int days)) days = 90; var cutoff = DateTime.UtcNow.AddDays(-days).ToFileTime(); try { await _currentSession.ExecuteAsync(conn => { var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(&(objectClass=computer)(lastLogonTimestamp<={cutoff}))", SearchScope.Subtree, "distinguishedName", "name", "userAccountControl", "lastLogonTimestamp"); req.Controls.Add(new PageResultRequestControl(1000)); var resp = (SearchResponse)conn.SendRequest(req); foreach (SearchResultEntry entry in resp.Entries) { var uac = entry.Attributes["userAccountControl"]?[0]?.ToString(); InactiveComputers.Add(new UiComputerRecord { Dn = entry.DistinguishedName, Name = entry.Attributes["name"]?[0]?.ToString() ?? "", Status = (uac != null && (int.Parse(uac) & 0x2) == 0) ? "正常" : "已禁用", LastLogon = ParseFileTime(entry.Attributes["lastLogonTimestamp"]?[0]?.ToString()) }); } return true; }, default); } catch { } }
    private async Task CleanupInactiveAsync() { if (InactiveComputers.Count == 0 || _currentSession == null || Simulate) return; foreach (var pc in InactiveComputers.ToList()) { try { await _currentSession.ExecuteAsync(conn => { var mod = new DirectoryAttributeModification { Name = "userAccountControl", Operation = DirectoryAttributeOperation.Replace }; mod.Add("4098"); conn.SendRequest(new ModifyRequest(pc.Dn, mod)); conn.SendRequest(new ModifyDNRequest(pc.Dn, QuarantineOu, pc.Dn.Split(',')[0]) { DeleteOldRdn = true }); return true; }, default); InactiveComputers.Remove(pc); } catch { } } }
}