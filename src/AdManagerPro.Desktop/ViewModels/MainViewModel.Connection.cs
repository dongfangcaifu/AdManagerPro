using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Diagnostics;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Utils;

namespace AdManagerPro.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<string> AvailableDcs { get; } = new();
    public ObservableCollection<DiagStep> DiagSteps { get; } = new();
    public ObservableCollection<AdOrgUnitNode> OuTree { get; } = new();
    public ObservableCollection<AdObjectNode> OuObjects { get; } = new();
    public ObservableCollection<AdSiteRecord> Sites { get; } = new();
    public ObservableCollection<AdSubnetRecord> SelectedSiteSubnets { get; } = new();
    public ObservableCollection<AdSiteLinkRecord> SiteLinks { get; } = new();

    public ICommand DiagnoseCommand { get; private set; } = null!;
    public ICommand ConnectCommand { get; private set; } = null!;
    public ICommand SaveProfileCommand { get; private set; } = null!;
    public ICommand DeleteProfileCommand { get; private set; } = null!;
    public ICommand DiscoverDcsCommand { get; private set; } = null!;
    public ICommand LoadTreeCommand { get; private set; } = null!;
    public ICommand CreateOuCommand { get; private set; } = null!;
    public ICommand DeleteOuCommand { get; private set; } = null!;
    public ICommand LoadFsmoCommand { get; private set; } = null!;
    public ICommand LoadSitesCommand { get; private set; } = null!;
    public ICommand LoadDashboardCommand { get; private set; } = null!;
    public ICommand CompareDcsCommand { get; private set; } = null!;

    private string _domainDns = "iauto.com";
    public string DomainDns { get => _domainDns; set { _domainDns = value; OnPropertyChanged(); } }
    private string _username = "";
    public string Username { get => _username; set { _username = value; OnPropertyChanged(); } }
    private string _password = "";
    public string Password { get => _password; set { _password = value; OnPropertyChanged(); } }
    private bool _useLdaps = true;
    public bool UseLdaps { get => _useLdaps; set { _useLdaps = value; OnPropertyChanged(); } }

    private string? _selectedDc;
    public string? SelectedDc { get => _selectedDc; set { _selectedDc = value; OnPropertyChanged(); } }
    private string _dcHostA = "";
    public string DcHostA { get => _dcHostA; set { _dcHostA = value; OnPropertyChanged(); } }
    private string _dcHostB = "";
    public string DcHostB { get => _dcHostB; set { _dcHostB = value; OnPropertyChanged(); } }
    public ObservableCollection<DcDiffRecord> DcDiffs { get; } = new();

    private string _schemaMaster = "";
    public string SchemaMaster { get => _schemaMaster; set { _schemaMaster = value; OnPropertyChanged(); } }
    private string _domainNamingMaster = "";
    public string DomainNamingMaster { get => _domainNamingMaster; set { _domainNamingMaster = value; OnPropertyChanged(); } }
    private string _pdcEmulator = "";
    public string PdcEmulator { get => _pdcEmulator; set { _pdcEmulator = value; OnPropertyChanged(); } }
    private string _ridMaster = "";
    public string RidMaster { get => _ridMaster; set { _ridMaster = value; OnPropertyChanged(); } }
    private string _infrastructureMaster = "";
    public string InfrastructureMaster { get => _infrastructureMaster; set { _infrastructureMaster = value; OnPropertyChanged(); } }

    private string _newOuName = "";
    public string NewOuName { get => _newOuName; set { _newOuName = value; OnPropertyChanged(); } }
    private AdOrgUnitNode? _selectedOuNode;
    public AdOrgUnitNode? SelectedOuNode { get => _selectedOuNode; set { _selectedOuNode = value; OnPropertyChanged(); } }
    private string _currentOuPath = "";
    public string CurrentOuPath { get => _currentOuPath; set { _currentOuPath = value; OnPropertyChanged(); } }

    private AdSiteRecord? _selectedSite;
    public AdSiteRecord? SelectedSite { get => _selectedSite; set { _selectedSite = value; OnPropertyChanged(); _ = LoadSiteSubnetsAsync(); } }
    private string _newSubnetName = "";
    public string NewSubnetName { get => _newSubnetName; set { _newSubnetName = value; OnPropertyChanged(); } }

    private void InitConnectionCommands()
    {
        DiagnoseCommand = new RelayCommand(async _ => await RunDiagnoseAsync());
        ConnectCommand = new RelayCommand(async _ => await ConnectAsync());
        SaveProfileCommand = new RelayCommand(_ => SaveProfile());
        DeleteProfileCommand = new RelayCommand(_ => DeleteProfile());
        DiscoverDcsCommand = new RelayCommand(async _ => await DiscoverDcsAsync());
        LoadTreeCommand = new RelayCommand(async _ => await LoadOuTreeAsync());
        CreateOuCommand = new RelayCommand(async _ => await CreateOuAsync());
        DeleteOuCommand = new RelayCommand(async _ => await DeleteOuAsync());
        LoadFsmoCommand = new RelayCommand(async _ => await LoadFsmoAsync());
        LoadSitesCommand = new RelayCommand(async _ => await LoadSitesAsync());
        CompareDcsCommand = new RelayCommand(async _ => await CompareDcsAsync());
    }

    private async Task ConnectAsync() 
    { 
        StatusText = "正在连接并体检...";
        try 
        { 
            _currentSession = _sessions.GetOrCreate(BuildProfile()); 
            await _currentSession.GetConnectionAsync(default); 
            var dc = _currentSession.CurrentDc ?? "UnknownDC";
            StatusText = $"已连接，实际 DC：{dc}"; 
            bool tcpOk = false;
            try 
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                var connectTask = tcp.ConnectAsync(dc, UseLdaps ? 636 : 389);
                if (await Task.WhenAny(connectTask, Task.Delay(3000)) == connectTask && tcp.Connected) tcpOk = true;
            } 
            catch { }
            AddLog("连接测试", dc, $"TCP {(UseLdaps ? 636 : 389)} 端口: {(tcpOk ? "可达" : "不可达 (请检查防火墙)")}");
            if (UseLdaps) AddLog("连接测试", dc, "LDAPS 加密通道已建立");
            else AddLog("连接测试", dc, "警告：当前为 LDAP 明文连接");

            try
            {
                await _currentSession.ExecuteAsync(conn => 
                {
                    var req = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "defaultNamingContext");
                    var resp = (SearchResponse)conn.SendRequest(req);
                    if (resp.Entries.Count > 0) AddLog("证书验证", dc, "RootDSE 读取成功，证书验证通过");
                    return true;
                }, default);
            }
            catch (Exception ex) { AddLog("证书验证", dc, $"失败: {ex.Message}"); }
            AddLog("建立连接", DomainDns, "成功"); 
        } 
        catch (Exception ex) { StatusText = $"连接失败: {ex.Message}"; AddLog("建立连接", DomainDns, $"失败: {ex.Message}"); } 
    }

    private void SaveProfile() 
    { 
        if (string.IsNullOrWhiteSpace(DomainDns) || string.IsNullOrWhiteSpace(Username)) return; 
        var profile = new DomainProfile { Name = $"{Username}@{DomainDns}", DomainDns = DomainDns, BaseDn = LdapPath.ToDn(DomainDns), Username = Username, UseLdaps = UseLdaps, EncryptedPassword = ProfileStore.Protect(Password) }; 
        var existing = SavedProfiles.FirstOrDefault(p => p.Name == profile.Name); 
        if (existing != null) profile.Id = existing.Id; 
        _profileStore.Save(profile); 
        LoadProfiles(); 
    }

    private void DeleteProfile() { if (SelectedProfile != null) SavedProfiles.Remove(SelectedProfile); }
    private async Task RunDiagnoseAsync() { DiagSteps.Clear(); try { var steps = await _diag.RunAsync(BuildProfile(), Username, Password, default); foreach (var s in steps) DiagSteps.Add(s); } catch { } }

    private async Task DiscoverDcsAsync() { StatusText = "正在通过 DNS 发现候选域控..."; try { var selector = new DcSelector(); var cands = await selector.GetCandidateDcsAsync(BuildProfile(), default); AvailableDcs.Clear(); foreach (var c in cands) AvailableDcs.Add(c.Host); if (AvailableDcs.Count > 0) { if (string.IsNullOrWhiteSpace(SelectedDc)) SelectedDc = AvailableDcs.First(); if (string.IsNullOrWhiteSpace(DcHostA)) DcHostA = AvailableDcs.First(); if (string.IsNullOrWhiteSpace(DcHostB)) DcHostB = AvailableDcs.Last(); StatusText = $"成功发现 {AvailableDcs.Count} 个候选域控"; } else { StatusText = "未发现任何可用域控"; } } catch (Exception ex) { StatusText = $"发现失败: {ex.Message}"; } }

    private async Task LoadFsmoAsync()
    {
        if (_currentSession == null) return;
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var baseDn = _currentSession.Profile.EffectiveBaseDn;
                string GetFsmo(string dn) { try { var req = new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "fSMORoleOwner"); var resp = (SearchResponse)conn.SendRequest(req); if (resp.Entries.Count == 0) return "未找到"; var ownerDn = resp.Entries[0].Attributes["fSMORoleOwner"]?[0]?.ToString(); if (string.IsNullOrEmpty(ownerDn)) return "未找到"; var parts = ownerDn.Split(','); return parts.Length > 1 ? parts[1].Replace("CN=", "") : ownerDn; } catch { return "查询失败"; } }
                PdcEmulator = GetFsmo(baseDn); RidMaster = GetFsmo($"CN=RID Manager$,CN=System,{baseDn}"); InfrastructureMaster = GetFsmo($"CN=Infrastructure,{baseDn}");
                var rootReq = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "configurationNamingContext", "schemaNamingContext");
                var rootResp = (SearchResponse)conn.SendRequest(rootReq);
                var configNc = rootResp.Entries[0].Attributes["configurationNamingContext"]?[0]?.ToString();
                var schemaNc = rootResp.Entries[0].Attributes["schemaNamingContext"]?[0]?.ToString();
                if (!string.IsNullOrEmpty(schemaNc)) SchemaMaster = GetFsmo(schemaNc); if (!string.IsNullOrEmpty(configNc)) DomainNamingMaster = GetFsmo($"CN=Partitions,{configNc}");
                return true;
            }, default);
            StatusText = "FSMO 角色查询完成";
        }
        catch (Exception ex) { StatusText = $"FSMO 查询失败: {ex.Message}"; }
    }

    private async Task CompareDcsAsync() { if (_currentSession == null) return; DcDiffs.Clear(); var hostA = DcHostA?.Trim().Replace("LDAP://", "").Replace("ldap://", "") ?? ""; var hostB = DcHostB?.Trim().Replace("LDAP://", "").Replace("ldap://", "") ?? ""; if (string.IsNullOrEmpty(hostA) || string.IsNullOrEmpty(hostB)) return; StatusText = $"正在对比 {hostA} 与 {hostB}..."; try { var filter = "(objectCategory=person)"; var attrs = new[] { "sAMAccountName", "userAccountControl", "lastLogonTimestamp", "pwdLastSet" }; var dataA = await FetchFromSpecificDc(hostA, filter, attrs); var dataB = await FetchFromSpecificDc(hostB, filter, attrs); foreach (var kvp in dataA) { if (dataB.TryGetValue(kvp.Key, out var rB) && rB != null) { if (kvp.Value.GetValueOrDefault("uac") != rB.GetValueOrDefault("uac")) DcDiffs.Add(new() { SamAccountName = kvp.Key, DiffDetail = "UAC 不一致" }); if (kvp.Value.GetValueOrDefault("pwd") != rB.GetValueOrDefault("pwd")) DcDiffs.Add(new() { SamAccountName = kvp.Key, DiffDetail = "密码时间不一致" }); } else DcDiffs.Add(new() { SamAccountName = kvp.Key, DiffDetail = "仅在 A 存在" }); } StatusText = $"对比完成，差异 {DcDiffs.Count} 处"; } catch (Exception ex) { StatusText = $"对比失败: {ex.Message}"; } }

    private async Task<Dictionary<string, Dictionary<string, string>>> FetchFromSpecificDc(string host, string filter, string[] attrs) { var result = new Dictionary<string, Dictionary<string, string>>(); var p = _currentSession!.Profile; host = host.Trim().Replace("LDAPS://", "", StringComparison.OrdinalIgnoreCase).Replace("LDAP://", "", StringComparison.OrdinalIgnoreCase).Split(':')[0]; int port = p.UseLdaps ? 636 : 389; using var conn = new LdapConnection(new LdapDirectoryIdentifier(host, port, true, false)); conn.SessionOptions.SecureSocketLayer = p.UseLdaps; conn.AuthType = AuthType.Basic; conn.Credential = new System.Net.NetworkCredential(p.Username.Contains('\\') ? p.Username : $"{p.DomainDns.Split('.')[0].ToUpper()}\\{p.Username}", ProfileStore.Unprotect(p.EncryptedPassword)); if (p.UseLdaps) conn.SessionOptions.VerifyServerCertificate = (_, _) => true; conn.Bind(); foreach (char c in "abcdefghijklmnopqrstuvwxyz0123456789") { try { var resp = (SearchResponse)conn.SendRequest(new SearchRequest(p.EffectiveBaseDn, $"(&{filter}(sAMAccountName={c}*))", SearchScope.Subtree, attrs)); foreach (SearchResultEntry entry in resp.Entries) { var sam = entry.Attributes["sAMAccountName"]?[0]?.ToString(); if (!string.IsNullOrEmpty(sam)) result[sam] = new() { { "uac", entry.Attributes["userAccountControl"]?[0]?.ToString() ?? "0" }, { "pwd", entry.Attributes["pwdLastSet"]?[0]?.ToString() ?? "0" } }; } } catch { } } return await Task.FromResult(result); }

    private async Task LoadOuTreeAsync() { if (_currentSession == null) return; OuTree.Clear(); try { var all = new List<AdOrgUnitNode>(); await _currentSession.ExecuteAsync(conn => { var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, "(objectClass=organizationalUnit)", SearchScope.Subtree, "distinguishedName", "name"); req.Controls.Add(new PageResultRequestControl(1000)); var resp = (SearchResponse)conn.SendRequest(req); foreach (SearchResultEntry entry in resp.Entries) all.Add(new AdOrgUnitNode { Name = entry.Attributes["name"]?[0]?.ToString() ?? "", Dn = entry.DistinguishedName }); return true; }, default); var root = new AdOrgUnitNode { Name = "域根节点", Dn = _currentSession.Profile.EffectiveBaseDn }; OuTree.Add(root); foreach (var node in all.OrderBy(o => o.Dn.Length)) { var parent = FindNodeByDn(OuTree, node.Dn.Substring(node.Dn.IndexOf(',') + 1)) ?? root; parent.Children.Add(node); } } catch { } }
    private AdOrgUnitNode? FindNodeByDn(IEnumerable<AdOrgUnitNode> nodes, string dn) { foreach (var node in nodes) { if (node.Dn.Equals(dn, StringComparison.OrdinalIgnoreCase)) return node; var found = FindNodeByDn(node.Children, dn); if (found != null) return found; } return null; }
        public int DashTotalUsers { get; private set; }
    public int DashActiveUsers { get; private set; }
    public int DashDisabledUsers { get; private set; }
    public int DashLockedUsers { get; private set; }
    public int DashTotalComputers { get; private set; }

    private int GetCount(LdapConnection conn, string baseDn, string filter) { var req = new SearchRequest(baseDn, filter, SearchScope.Subtree, "1.1"); req.Controls.Add(new PageResultRequestControl(1000)); int count = 0; while (true) { var resp = (SearchResponse)conn.SendRequest(req); count += resp.Entries.Count; var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault(); if (page == null || page.Cookie.Length == 0) break; req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie; } return count; }

    private async Task LoadDashboardAsync() 
    { 
        if (_currentSession == null) { MessageBox.Show("请先连接域控"); return; } 
        StatusText = "正在加载概览仪表板数据..."; 
        try 
        { 
            await _currentSession.ExecuteAsync(conn => 
            { 
                var baseDn = _currentSession.Profile.EffectiveBaseDn; 
                DashTotalUsers = GetCount(conn, baseDn, "(objectCategory=person)"); 
                DashActiveUsers = GetCount(conn, baseDn, "(&(objectCategory=person)(!(userAccountControl:1.2.840.113556.1.4.803:=2)))"); 
                DashDisabledUsers = DashTotalUsers - DashActiveUsers; 
                DashLockedUsers = GetCount(conn, baseDn, "(&(objectCategory=person)(lockoutTime>=1))"); 
                DashTotalComputers = GetCount(conn, baseDn, "(objectCategory=computer)"); 
                return true; 
            }, default); 
            OnPropertyChanged(nameof(DashTotalUsers));
            OnPropertyChanged(nameof(DashActiveUsers));
            OnPropertyChanged(nameof(DashDisabledUsers));
            OnPropertyChanged(nameof(DashLockedUsers));
            OnPropertyChanged(nameof(DashTotalComputers));
            StatusText = "仪表板数据刷新完成"; 
        } 
        catch (Exception ex) { StatusText = $"仪表板刷新失败: {ex.Message}"; } 
    }
public async Task SetSelectedOuNode(AdOrgUnitNode node) { SelectedOuNode = node; await LoadOuObjectsAsync(node); }
    private async Task CreateOuAsync() { if (_currentSession == null || SelectedOuNode == null || string.IsNullOrWhiteSpace(NewOuName) || Simulate) return; try { await _currentSession.ExecuteAsync(conn => { conn.SendRequest(new AddRequest($"OU={NewOuName},{SelectedOuNode.Dn}", new DirectoryAttribute[] { new DirectoryAttribute("objectClass", "organizationalUnit"), new DirectoryAttribute("name", NewOuName) })); return true; }, default); NewOuName = ""; await LoadOuTreeAsync(); } catch { } }
    private async Task DeleteOuAsync() { if (_currentSession == null || SelectedOuNode == null || Simulate) return; if (MessageBox.Show($"确定删除 {SelectedOuNode.Name} 吗？", "确认", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return; try { await _currentSession.ExecuteAsync(conn => { conn.SendRequest(new DeleteRequest(SelectedOuNode.Dn)); return true; }, default); await LoadOuTreeAsync(); } catch { } }

    public async Task LoadOuObjectsAsync(AdOrgUnitNode node) { if (_currentSession == null) return; OuObjects.Clear(); CurrentOuPath = node.Dn; try { await _currentSession.ExecuteAsync(conn => { var req = new SearchRequest(node.Dn, "(|(objectClass=user)(objectClass=computer)(objectClass=group))", SearchScope.OneLevel, "distinguishedName", "name", "objectClass", "sAMAccountName", "description", "employeeID", "mail", "userAccountControl"); req.Controls.Add(new PageResultRequestControl(1000)); var resp = (SearchResponse)conn.SendRequest(req); foreach (SearchResultEntry entry in resp.Entries) { var classes = entry.Attributes["objectClass"].GetValues(typeof(string)).Cast<string>(); var uac = entry.Attributes["userAccountControl"]?[0]?.ToString(); OuObjects.Add(new AdObjectNode { Type = classes.Contains("computer") ? "计算机" : (classes.Contains("group") ? "组" : "用户"), Name = entry.Attributes["name"]?[0]?.ToString() ?? "", Dn = entry.DistinguishedName, SamAccountName = entry.Attributes["sAMAccountName"]?[0]?.ToString() ?? "", Description = entry.Attributes["description"]?[0]?.ToString() ?? "", EmployeeID = entry.Attributes["employeeID"]?[0]?.ToString() ?? "", Email = entry.Attributes["mail"]?[0]?.ToString() ?? "", Status = (uac != null && (int.Parse(uac) & 0x2) == 0) ? "正常" : "已禁用" }); } return true; }, default); } catch { } }
    
            public async Task ShowObjectPropertiesAsync(string dn) 
    { 
        if (_currentSession == null) return; 
        try 
        { 
            string memberOfStr = "";
            await _currentSession.ExecuteAsync(conn => 
            { 
                // 只查询 memberOf 属性
                var req = new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "memberOf"); 
                var resp = (SearchResponse)conn.SendRequest(req); 
                if (resp.Entries.Count > 0) 
                { 
                    var attr = resp.Entries[0].Attributes["memberOf"];
                    if (attr != null)
                    {
                        var vals = attr.GetValues(typeof(string)).Cast<string>(); 
                        memberOfStr = string.Join(" | ", vals); 
                    }
                } 
                return true; 
            }, default); 

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("【所属组群】");
            
            if (string.IsNullOrWhiteSpace(memberOfStr))
            {
                sb.AppendLine(" - 无 (该对象不在任何组中)");
            }
            else
            {
                // 过滤掉 OU 和 DC，只保留组名 (CN)
                foreach (var g in memberOfStr.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var groupName = g.Split(',')[0].Replace("CN=", "");
                    sb.AppendLine($" - {groupName}");
                }
            }

            MessageBox.Show(sb.ToString(), $"隶属组信息", MessageBoxButton.OK, MessageBoxImage.Information); 
        } 
        catch (Exception ex) { MessageBox.Show($"读取组信息失败: {ex.Message}"); } 
    }
private async Task LoadSitesAsync() { if (_currentSession == null) return; Sites.Clear(); SiteLinks.Clear(); try { await _currentSession.ExecuteAsync(conn => { var rootReq = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "configurationNamingContext"); var rootResp = (SearchResponse)conn.SendRequest(rootReq); var configNc = rootResp.Entries[0].Attributes["configurationNamingContext"]?[0]?.ToString(); if (string.IsNullOrEmpty(configNc)) return false; var siteResp = (SearchResponse)conn.SendRequest(new SearchRequest($"CN=Sites,{configNc}", "(objectClass=site)", SearchScope.OneLevel, "distinguishedName", "cn", "description")); foreach (SearchResultEntry entry in siteResp.Entries) Sites.Add(new AdSiteRecord { Dn = entry.DistinguishedName, Name = entry.Attributes["cn"]?[0]?.ToString() ?? "", Description = entry.Attributes["description"]?[0]?.ToString() ?? "" }); var linkResp = (SearchResponse)conn.SendRequest(new SearchRequest($"CN=IP,CN=Inter-Site Transports,CN=Sites,{configNc}", "(objectClass=siteLink)", SearchScope.OneLevel, "cn", "siteList", "replInterval", "cost")); foreach (SearchResultEntry entry in linkResp.Entries) { var siteNames = (entry.Attributes["siteList"]?.GetValues(typeof(string)).Cast<string>().ToList() ?? new List<string>()).Select(dn => dn.Split(',')[0].Replace("CN=", "")).ToList(); SiteLinks.Add(new AdSiteLinkRecord { Name = entry.Attributes["cn"]?[0]?.ToString() ?? "", Sites = string.Join(", ", siteNames), ReplicationInterval = entry.Attributes["replInterval"]?[0]?.ToString() ?? "180", Cost = entry.Attributes["cost"]?[0]?.ToString() ?? "100" }); } return true; }, default); } catch { } }

        private async Task LoadSiteSubnetsAsync()
    {
        if (_currentSession == null || SelectedSite == null) return;
        SelectedSiteSubnets.Clear();
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var resp = (SearchResponse)conn.SendRequest(new SearchRequest(SelectedSite.Dn, "(objectClass=subnet)", SearchScope.OneLevel, "distinguishedName", "cn", "description"));
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    SelectedSiteSubnets.Add(new AdSubnetRecord
                    {
                        Dn = entry.DistinguishedName,
                        Name = entry.Attributes["cn"]?[0]?.ToString() ?? "",
                        Description = entry.Attributes["description"]?[0]?.ToString() ?? ""
                    });
                }
                return true;
            }, default);
        }
        catch (Exception ex)
        {
            AddLog("站点子网", SelectedSite.Name, $"加载失败: {ex.Message}");
        }
    } 

    public async Task AddSubnetToSiteAsync(AdSiteRecord site, string subnetName) { if (_currentSession == null || Simulate || string.IsNullOrWhiteSpace(subnetName)) return; try { await _currentSession.ExecuteAsync(conn => { conn.SendRequest(new AddRequest($"CN={subnetName},{site.Dn}", new DirectoryAttribute[] { new DirectoryAttribute("objectClass", "subnet"), new DirectoryAttribute("cn", subnetName) })); return true; }, default); await LoadSiteSubnetsAsync(); } catch { } }
}