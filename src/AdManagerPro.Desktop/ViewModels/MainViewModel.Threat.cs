using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.CrossDomain;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.ThreatDetection;

namespace AdManagerPro.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private ThreatDetectionService _threatService = null!;
    private CrossDomainService _crossDomainService = null!;

    public ObservableCollection<PrivilegedUserRecord> PrivilegedUsers { get; } = new();
    public ObservableCollection<LockedAccountRecord> LockedAccounts { get; } = new();
    public ObservableCollection<ThreatDetectionService.SpnRiskRecord> SpnRiskList { get; } = new();
    public ObservableCollection<ThreatDetectionService.DelegationRecord> DelegationList { get; } = new();
    
    public ObservableCollection<DomainTrustRecord> DomainTrusts { get; } = new();
    public ObservableCollection<CrossDomainDiffItem> CrossDomainDiffs { get; } = new();
    public ObservableCollection<DomainProfile> CrossDomainList { get; } = new();

    public ICommand ScanThreatsCommand { get; private set; } = null!;
    public ICommand AuditSpnCommand { get; private set; } = null!;
    public ICommand AuditDelegationCommand { get; private set; } = null!;
    public ICommand LoadTrustsCommand { get; private set; } = null!;
    public ICommand CompareDomainsCommand { get; private set; } = null!;

    private int _threatHighRiskCount;
    public int ThreatHighRiskCount { get => _threatHighRiskCount; set { _threatHighRiskCount = value; OnPropertyChanged(); } }
    private int _threatMediumRiskCount;
    public int ThreatMediumRiskCount { get => _threatMediumRiskCount; set { _threatMediumRiskCount = value; OnPropertyChanged(); } }
    private int _threatLockedCount;
    public int ThreatLockedCount { get => _threatLockedCount; set { _threatLockedCount = value; OnPropertyChanged(); } }

    private DomainProfile? _crossDomainA;
    public DomainProfile? CrossDomainA { get => _crossDomainA; set { _crossDomainA = value; OnPropertyChanged(); } }
    private DomainProfile? _crossDomainB;
    public DomainProfile? CrossDomainB { get => _crossDomainB; set { _crossDomainB = value; OnPropertyChanged(); } }

    private void InitThreatCommands()
    {
        _crossDomainService = new CrossDomainService(_sessions);
        _threatService = new ThreatDetectionService(_sessions);

        ScanThreatsCommand = new RelayCommand(async _ => await ScanThreatsAsync());
        AuditSpnCommand = new RelayCommand(async _ => await AuditSpnAsync());
        AuditDelegationCommand = new RelayCommand(async _ => await AuditDelegationAsync());
        LoadTrustsCommand = new RelayCommand(async _ => await LoadTrustsAsync());
        CompareDomainsCommand = new RelayCommand(async _ => await CompareDomainsAsync());
    }

    private async Task AuditSpnAsync() { if (_currentSession == null) return; StatusText = "正在扫描 SPN 暴露面..."; try { SpnRiskList.Clear(); var list = await _threatService.AuditSpnExposureAsync(_currentSession.Profile, default); foreach (var item in list) SpnRiskList.Add(item); StatusText = $"SPN 扫描完成，发现 {list.Count} 个暴露账户。"; } catch (Exception ex) { StatusText = $"扫描失败: {ex.Message}"; } }
    private async Task AuditDelegationAsync() { if (_currentSession == null) return; StatusText = "正在扫描委派配置..."; try { DelegationList.Clear(); var list = await _threatService.AuditDelegationAsync(_currentSession.Profile, default); foreach (var item in list) DelegationList.Add(item); StatusText = $"委派扫描完成，发现 {list.Count} 个配置项。"; } catch (Exception ex) { StatusText = $"扫描失败: {ex.Message}"; } }
    private async Task ScanThreatsAsync() { if (_currentSession == null) return; StatusText = "正在执行安全威胁扫描..."; PrivilegedUsers.Clear(); LockedAccounts.Clear(); ThreatHighRiskCount = 0; ThreatMediumRiskCount = 0; ThreatLockedCount = 0; try { var privileged = await _threatService.AuditPrivilegedGroupsAsync(_currentSession.Profile, default); foreach (var p in privileged) PrivilegedUsers.Add(p); var locked = await _threatService.GetLockedAccountsAsync(_currentSession.Profile, default); foreach (var l in locked) LockedAccounts.Add(l); ThreatHighRiskCount = PrivilegedUsers.Count(x => x.RiskLevel == "High"); ThreatMediumRiskCount = PrivilegedUsers.Count(x => x.RiskLevel == "Medium"); ThreatLockedCount = LockedAccounts.Count; StatusText = $"威胁扫描完成。发现高危特权账户 {ThreatHighRiskCount} 个，被锁定账户 {ThreatLockedCount} 个。"; } catch (Exception ex) { StatusText = $"扫描失败: {ex.Message}"; } }
    
    private async Task LoadTrustsAsync() { if (_currentSession == null) return; try { DomainTrusts.Clear(); var list = await _crossDomainService.GetTrustsAsync(_currentSession.Profile, default); foreach (var t in list) DomainTrusts.Add(t); StatusText = $"读取到 {DomainTrusts.Count} 条信任关系"; } catch (Exception ex) { MessageBox.Show($"读取信任失败: {ex.Message}"); } }
    private async Task CompareDomainsAsync() { if (CrossDomainA == null || CrossDomainB == null) return; StatusText = "正在拉取两个域的资产清单，请稍候..."; CrossDomainDiffs.Clear(); try { var usersA = await _crossDomainService.FetchNamesAsync(CrossDomainA, "user", default); var usersB = await _crossDomainService.FetchNamesAsync(CrossDomainB, "user", default); var compsA = await _crossDomainService.FetchNamesAsync(CrossDomainA, "computer", default); var compsB = await _crossDomainService.FetchNamesAsync(CrossDomainB, "computer", default); var groupsA = await _crossDomainService.FetchNamesAsync(CrossDomainA, "group", default); var groupsB = await _crossDomainService.FetchNamesAsync(CrossDomainB, "group", default); void Diff(string type, HashSet<string> a, HashSet<string> b) { foreach (var name in a.Except(b, StringComparer.OrdinalIgnoreCase)) CrossDomainDiffs.Add(new CrossDomainDiffItem { ObjectType = type, Name = name, ExistsInA = "✅", ExistsInB = "❌" }); foreach (var name in b.Except(a, StringComparer.OrdinalIgnoreCase)) CrossDomainDiffs.Add(new CrossDomainDiffItem { ObjectType = type, Name = name, ExistsInA = "❌", ExistsInB = "✅" }); } Diff("用户", usersA, usersB); Diff("计算机", compsA, compsB); Diff("组", groupsA, groupsB); StatusText = $"对比完成：A 用户 {usersA.Count} / B 用户 {usersB.Count}，差异项 {CrossDomainDiffs.Count}"; } catch (Exception ex) { StatusText = $"对比失败: {ex.Message}"; } }
}