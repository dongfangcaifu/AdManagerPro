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
using AdManagerPro.Core.Operations;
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
    private readonly Dictionary<string, string> _dcAddressMap = new(StringComparer.OrdinalIgnoreCase);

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
    public ICommand SwitchDomainCommand { get; private set; } = null!;
    public string CurrentDomainDisplay
    {
        get
        {
            var p = _currentSession?.Profile;
            if (p == null) return "(未连接)";
            if (!string.IsNullOrWhiteSpace(p.Name)) return p.Name;
            return string.IsNullOrWhiteSpace(p.DomainDns) ? "(未连接)" : p.DomainDns;
        }
    }

    private DomainProfile? _selectedSwitchProfile;
    public DomainProfile? SelectedSwitchProfile { get => _selectedSwitchProfile; set { _selectedSwitchProfile = value; OnPropertyChanged(); } }

    private string _domainDns = "iauto.com";
    public string DomainDns { get => _domainDns; set { _domainDns = value; OnPropertyChanged(); } }
    private string _username = "";
    public string Username { get => _username; set { _username = value; OnPropertyChanged(); } }
    private string _password = "";
    public string Password { get => _password; set { _password = value; OnPropertyChanged(); } }

    private bool _useLdaps = true;
    public bool UseLdaps
    {
        get => _useLdaps;
        set
        {
            _useLdaps = value;
            if (!value && _allowUntrustedCert)
            {
                _allowUntrustedCert = false;
                OnPropertyChanged(nameof(AllowUntrustedCert));
            }
            OnPropertyChanged();
        }
    }

    private bool _allowUntrustedCert = false;
    public bool AllowUntrustedCert
    {
        get => _allowUntrustedCert;
        set
        {
            _allowUntrustedCert = value;
            if (value && !_useLdaps)
            {
                _useLdaps = true;
                OnPropertyChanged(nameof(UseLdaps));
            }
            OnPropertyChanged();
        }
    }

    private string? _selectedDc;
    public string? SelectedDc
    {
        get => _selectedDc;
        set { _selectedDc = NormalizeDcHost(value); OnPropertyChanged(); }
    }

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

    private static string NormalizeDcHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var s = value.Trim();
        var space = s.IndexOf(' ');
        if (space > 0) s = s.Substring(0, space);
        var paren = s.IndexOf('(');
        if (paren > 0) s = s.Substring(0, paren).Trim();
        return s.TrimEnd('.');
    }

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
        SwitchDomainCommand = new RelayCommand(async _ => await SwitchDomainAsync());
    }

    private async Task ConnectAsync()
    {
        StatusText = "正在连接并体检...";
        try
        {
            _currentSession = _sessions.GetOrCreate(BuildProfile());
            await _currentSession.GetConnectionAsync(default);
            _profileStore.Save(_currentSession.Profile);
            LoadProfiles();
            SelectedProfile = SavedProfiles.FirstOrDefault(p => p.Id == _currentSession.Profile.Id);
            SelectedSwitchProfile = SavedProfiles.FirstOrDefault(p => p.Id == _currentSession.Profile.Id);

            MemberPrefix = _currentSession.Profile.MemberPrefix;
            MemberSuffix = _currentSession.Profile.MemberSuffix;
            AllowUntrustedCert = _currentSession.Profile.AllowUntrustedCert;
            var dc = _currentSession.CurrentDc ?? "UnknownDC";
            StatusText = $"已连接，实际 DC：{dc}";
            bool tcpOk = false;
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                var connectTask = tcp.ConnectAsync(dc, UseLdaps ? 636 : 389);
                if (await Task.WhenAny(connectTask, Task.Delay(3000)) == connectTask && tcp.Connected) tcpOk = true;
            }
            catch (Exception ex) { Serilog.Log.Error(ex, "连接页操作异常"); }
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
            OnPropertyChanged(nameof(CurrentDomainDisplay));
            await LoadDcsFromAdAsync();
        }
        catch (Exception ex) { StatusText = $"连接失败: {ex.Message}"; AddLog("建立连接", DomainDns, $"失败: {ex.Message}"); }
    }

    private async Task SwitchDomainAsync()
    {
        if (SelectedSwitchProfile == null)
        {
            MessageBox.Show("请先选择一个域档案。");
            return;
        }

        var target = SelectedSwitchProfile;
        Users.Clear();
        Computers.Clear();
        Groups.Clear();
        GroupMembers.Clear();
        OuTree.Clear();
        OuObjects.Clear();
        AuditLogs.Clear();
        DeletedObjects.Clear();
        AvailableDcs.Clear();
        _dcAddressMap.Clear();
        DcHostA = "";
        DcHostB = "";

        DomainDns = target.DomainDns;
        Username = target.Username;
        UseLdaps = target.UseLdaps;
        AllowUntrustedCert = target.AllowUntrustedCert;
        MemberPrefix = target.MemberPrefix ?? "";
        MemberSuffix = target.MemberSuffix ?? "";
        SelectedDc = target.PreferredDcs?.FirstOrDefault() ?? "";
        try { Password = ProfileStore.Unprotect(target.EncryptedPassword); }
        catch { Password = ""; }

        AddUiLog("切换域", target.Name, "开始连接");
        if (string.IsNullOrWhiteSpace(SelectedDc))
        {
            AddUiLog("切换域", target.Name, "档案未保存首选 DC；单标签域需手动填写首选 DC");
            StatusText = "该域档案没有保存首选 DC，请在“指定首选域控”填写后点击“连接并测试”。";
        }
        await ConnectAsync();
        await DiscoverDcsAsync();
        OnPropertyChanged(nameof(CurrentDomainDisplay));
    }

    private void SaveProfile()
    {
        if (string.IsNullOrWhiteSpace(DomainDns) || string.IsNullOrWhiteSpace(Username)) return;
        var profile = new DomainProfile
        {
            Name = $"{Username}@{DomainDns}",
            DomainDns = DomainDns,
            BaseDn = LdapPath.ToDn(DomainDns),
            Username = Username,
            UseLdaps = UseLdaps,
            AllowUntrustedCert = AllowUntrustedCert,
            EncryptedPassword = ProfileStore.Protect(Password),
            MemberPrefix = MemberPrefix,
            MemberSuffix = MemberSuffix
        };
        var selected = NormalizeDcHost(SelectedDc);
        if (!string.IsNullOrWhiteSpace(selected))
            profile.PreferredDcs.Add(selected);

        var existing = SavedProfiles.FirstOrDefault(p => p.Name == profile.Name);
        if (existing != null)
        {
            profile.Id = existing.Id;
            foreach (var dc in existing.PreferredDcs)
                if (!string.IsNullOrWhiteSpace(dc) &&
                    !profile.PreferredDcs.Contains(dc, StringComparer.OrdinalIgnoreCase))
                    profile.PreferredDcs.Add(dc);
        }
        _profileStore.Save(profile);
        LoadProfiles();
        OnPropertyChanged(nameof(CurrentDomainDisplay));
    }

    private void DeleteProfile() { if (SelectedProfile != null) SavedProfiles.Remove(SelectedProfile); }

    private async Task RunDiagnoseAsync()
    {
        DiagSteps.Clear();
        try
        {
            var steps = await _diag.RunAsync(BuildProfile(), Username, Password, default);
            foreach (var s in steps) DiagSteps.Add(s);
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "连接页操作异常"); }

        try
        {
            var selector = new DcSelector();
            var cands = await selector.GetCandidateDcsAsync(BuildProfile(), default);
            var detail = cands.Count == 0
                ? "未发现候选 DC（单标签域若 DNS 无 SRV，请手动填写首选 DC 并连接）"
                : string.Join("; ", cands.Select(c => string.IsNullOrWhiteSpace(c.Addresses) ? c.Host : $"{c.Host} ({c.Addresses})"));

            AddLog("DNS 发现", "候选 DC", detail);
            AddDiagStep("DNS 发现（候选与 IP）", cands.Count > 0 ? "Pass" : "Warning", detail);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "DNS 发现诊断异常");
        }
    }

    private async Task DiscoverDcsAsync()
    {
        StatusText = "正在通过 DNS 发现候选域控...";
        try
        {
            var selector = new DcSelector();
            var cands = await selector.GetCandidateDcsAsync(BuildProfile(), default);

            AvailableDcs.Clear();
            _dcAddressMap.Clear();
            foreach (var c in cands)
            {
                var display = string.IsNullOrWhiteSpace(c.Addresses) ? c.Host : $"{c.Host} ({c.Addresses})";
                AvailableDcs.Add(display);
                _dcAddressMap[c.Host] = c.Addresses ?? "";
            }

            var detail = cands.Count == 0
                ? "未发现候选 DC（单标签域若 DNS 无 SRV，请手动填写首选 DC 并连接，连接后会自动枚举 AD 内全部 DC）"
                : string.Join("; ", cands.Select(c => string.IsNullOrWhiteSpace(c.Addresses) ? c.Host : $"{c.Host} ({c.Addresses})"));

            AddLog("DNS 发现", "候选 DC", detail);
            AddDiagStep("DNS 发现（候选与 IP）", cands.Count > 0 ? "Pass" : "Warning", detail);

            if (cands.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(SelectedDc)) SelectedDc = cands[0].Host;
                if (string.IsNullOrWhiteSpace(DcHostA)) DcHostA = cands[0].Host;
                if (string.IsNullOrWhiteSpace(DcHostB)) DcHostB = cands[cands.Count - 1].Host;
                StatusText = $"成功发现 {cands.Count} 个候选域控";
            }
            else
            {
                StatusText = "未发现任何可用域控（可手动填写首选 DC）";
            }
        }
        catch (Exception ex) { StatusText = $"发现失败: {ex.Message}"; }
    }

    private void AddDiagStep(string name, string status, string detail)
    {
        try
        {
            var ds = DiagStatus.Skip;
            if (string.Equals(status, "Pass", StringComparison.OrdinalIgnoreCase))
                ds = DiagStatus.Pass;
            else if (string.Equals(status, "Fail", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(status, "Warning", StringComparison.OrdinalIgnoreCase))
                ds = DiagStatus.Fail;

            DiagSteps.Add(new DiagStep(name, ds, detail));
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "AddDiagStep 失败");
        }
    }

    private async Task LoadDcsFromAdAsync()
    {
        var session = _currentSession;
        if (session == null) return;

        try
        {
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await session.ExecuteAsync(conn =>
            {
                var rootReq = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "configurationNamingContext");
                var rootResp = (SearchResponse)conn.SendRequest(rootReq);
                var configNc = rootResp.Entries.Count > 0
                    ? rootResp.Entries[0].Attributes["configurationNamingContext"]?[0]?.ToString()
                    : "";
                if (string.IsNullOrWhiteSpace(configNc))
                    configNc = $"CN=Configuration,{session.Profile.EffectiveBaseDn}";

                var siteReq = new SearchRequest($"CN=Sites,{configNc}", "(objectClass=server)", SearchScope.Subtree, "dNSHostName", "cn");
                siteReq.Controls.Add(new PageResultRequestControl(1000));
                var siteResp = (SearchResponse)conn.SendRequest(siteReq);
                while (true)
                {
                    foreach (SearchResultEntry entry in siteResp.Entries)
                    {
                        var host = entry.Attributes["dNSHostName"]?[0]?.ToString();
                        if (string.IsNullOrWhiteSpace(host))
                            host = entry.Attributes["cn"]?[0]?.ToString();
                        if (!string.IsNullOrWhiteSpace(host)) hosts.Add(host.Trim());
                    }
                    var page = siteResp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                    if (page == null || page.Cookie.Length == 0) break;
                    siteReq.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                    siteResp = (SearchResponse)conn.SendRequest(siteReq);
                }

                try
                {
                    var dcReq = new SearchRequest(session.Profile.EffectiveBaseDn,
                        "(&(objectCategory=computer)(userAccountControl:1.2.840.113556.1.4.803:=8192))",
                        SearchScope.Subtree, "dNSHostName");
                    var dcResp = (SearchResponse)conn.SendRequest(dcReq);
                    foreach (SearchResultEntry entry in dcResp.Entries)
                    {
                        var host = entry.Attributes["dNSHostName"]?[0]?.ToString();
                        if (!string.IsNullOrWhiteSpace(host)) hosts.Add(host.Trim());
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "解析域控制器主机名失败");
                }
                return true;
            }, default);

            if (hosts.Count == 0)
            {
                AddLog("AD 域控枚举", "DC 列表", "未查询到域控对象");
                return;
            }

            var ordered = hosts.OrderBy(h => h, StringComparer.OrdinalIgnoreCase).ToList();
            var ipTasks = ordered.ToDictionary(h => h, h => System.Net.Dns.GetHostAddressesAsync(h));
            var details = new List<string>();
            _dcAddressMap.Clear();

            foreach (var h in ordered)
            {
                string ipText = "";
                try
                {
                    var addrs = await ipTasks[h];
                    ipText = string.Join(", ", addrs.Select(a => a.ToString()).Distinct());
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "解析域控制器 IP 地址失败");
                }
                _dcAddressMap[h] = ipText;
                details.Add(string.IsNullOrWhiteSpace(ipText) ? h : $"{h} ({ipText})");
            }

            AvailableDcs.Clear();
            foreach (var h in ordered)
            {
                var ip = _dcAddressMap[h];
                AvailableDcs.Add(string.IsNullOrWhiteSpace(ip) ? h : $"{h} ({ip})");
            }

            if (string.IsNullOrWhiteSpace(SelectedDc)) SelectedDc = ordered.FirstOrDefault() ?? "";
            else SelectedDc = NormalizeDcHost(SelectedDc);
            if (string.IsNullOrWhiteSpace(DcHostA)) DcHostA = ordered.FirstOrDefault() ?? "";
            if (string.IsNullOrWhiteSpace(DcHostB)) DcHostB = ordered.LastOrDefault() ?? "";

            var detail = string.Join("; ", details);
            AddLog("AD 域控枚举", $"共 {ordered.Count} 个 DC", detail);
            AddDiagStep("AD 域控枚举（候选与 IP）", "Pass", $"共 {ordered.Count} 个 DC：{detail}");
        }
        catch (Exception ex)
        {
            AddLog("AD 域控枚举", "失败", ex.Message);
            Serilog.Log.Error(ex, "AD 域控枚举失败");
        }
    }

    private async Task LoadFsmoAsync()
    {
        if (_currentSession == null) return;
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var baseDn = _currentSession.Profile.EffectiveBaseDn;
                string GetFsmo(string dn)
                {
                    try
                    {
                        var req = new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "fSMORoleOwner");
                        var resp = (SearchResponse)conn.SendRequest(req);
                        if (resp.Entries.Count == 0) return "未找到";
                        var ownerDn = resp.Entries[0].Attributes["fSMORoleOwner"]?[0]?.ToString();
                        if (string.IsNullOrEmpty(ownerDn)) return "未找到";
                        var parts = ownerDn.Split(',');
                        return parts.Length > 1 ? parts[1].Replace("CN=", "") : ownerDn;
                    }
                    catch { return "查询失败"; }
                }
                PdcEmulator = GetFsmo(baseDn);
                RidMaster = GetFsmo($"CN=RID Manager$,CN=System,{baseDn}");
                InfrastructureMaster = GetFsmo($"CN=Infrastructure,{baseDn}");
                var rootReq = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "configurationNamingContext", "schemaNamingContext");
                var rootResp = (SearchResponse)conn.SendRequest(rootReq);
                var configNc = rootResp.Entries[0].Attributes["configurationNamingContext"]?[0]?.ToString();
                var schemaNc = rootResp.Entries[0].Attributes["schemaNamingContext"]?[0]?.ToString();
                if (!string.IsNullOrEmpty(schemaNc)) SchemaMaster = GetFsmo(schemaNc);
                if (!string.IsNullOrEmpty(configNc)) DomainNamingMaster = GetFsmo($"CN=Partitions,{configNc}");
                return true;
            }, default);
            StatusText = "FSMO 角色查询完成";
        }
        catch (Exception ex) { StatusText = $"FSMO 查询失败: {ex.Message}"; }
    }

    private async Task CompareDcsAsync()
    {
        if (_currentSession == null) return;
        DcDiffs.Clear();
        var hostA = NormalizeDcHost(DcHostA);
        var hostB = NormalizeDcHost(DcHostB);
        if (string.IsNullOrEmpty(hostA) || string.IsNullOrEmpty(hostB)) return;
        StatusText = $"正在对比 {hostA} 与 {hostB}...";
        try
        {
            var filter = "(objectCategory=person)";
            var attrs = new[] { "sAMAccountName", "userAccountControl", "lastLogonTimestamp", "pwdLastSet" };
            var dataA = await FetchFromSpecificDc(hostA, filter, attrs);
            var dataB = await FetchFromSpecificDc(hostB, filter, attrs);
            foreach (var kvp in dataA)
            {
                if (dataB.TryGetValue(kvp.Key, out var rB) && rB != null)
                {
                    if (kvp.Value.GetValueOrDefault("uac") != rB.GetValueOrDefault("uac"))
                        DcDiffs.Add(new() { SamAccountName = kvp.Key, DiffDetail = "UAC 不一致" });
                    if (kvp.Value.GetValueOrDefault("pwd") != rB.GetValueOrDefault("pwd"))
                        DcDiffs.Add(new() { SamAccountName = kvp.Key, DiffDetail = "密码时间不一致" });
                }
                else
                    DcDiffs.Add(new() { SamAccountName = kvp.Key, DiffDetail = "仅在 A 存在" });
            }
            StatusText = $"对比完成，差异 {DcDiffs.Count} 处";
        }
        catch (Exception ex) { StatusText = $"对比失败: {ex.Message}"; }
    }

    private async Task<Dictionary<string, Dictionary<string, string>>> FetchFromSpecificDc(string host, string filter, string[] attrs)
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        var p = _currentSession!.Profile;
        host = NormalizeDcHost(host).Replace("LDAPS://", "", StringComparison.OrdinalIgnoreCase).Replace("LDAP://", "", StringComparison.OrdinalIgnoreCase).Split(':')[0];
        int port = p.UseLdaps ? 636 : 389;
        using var conn = new LdapConnection(new LdapDirectoryIdentifier(host, port, true, false));
        conn.SessionOptions.SecureSocketLayer = p.UseLdaps;
        conn.AuthType = AuthType.Basic;
        conn.Credential = new System.Net.NetworkCredential(
            p.Username.Contains('\\') ? p.Username : $"{p.DomainDns.Split('.')[0].ToUpper()}\\{p.Username}",
            ProfileStore.Unprotect(p.EncryptedPassword));
        if (p.UseLdaps && p.AllowUntrustedCert)
            conn.SessionOptions.VerifyServerCertificate = (_, _) => true;
        conn.Bind();
        foreach (char c in "abcdefghijklmnopqrstuvwxyz0123456789")
        {
            try
            {
                var resp = (SearchResponse)conn.SendRequest(new SearchRequest(p.EffectiveBaseDn, $"(&{filter}(sAMAccountName={c}*))", SearchScope.Subtree, attrs));
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var sam = entry.Attributes["sAMAccountName"]?[0]?.ToString();
                    if (!string.IsNullOrEmpty(sam))
                        result[sam] = new()
                        {
                            { "uac", entry.Attributes["userAccountControl"]?[0]?.ToString() ?? "0" },
                            { "pwd", entry.Attributes["pwdLastSet"]?[0]?.ToString() ?? "0" }
                        };
                }
            }
            catch (Exception ex) { Serilog.Log.Error(ex, "连接页操作异常"); }
        }
        return await Task.FromResult(result);
    }

    private async Task LoadOuTreeAsync()
    {
        if (_currentSession == null) return;
        OuTree.Clear();
        try
        {
            var all = new List<AdOrgUnitNode>();
            await _currentSession.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, "(objectClass=organizationalUnit)", SearchScope.Subtree, "distinguishedName", "name");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                    all.Add(new AdOrgUnitNode { Name = entry.Attributes["name"]?[0]?.ToString() ?? "", Dn = entry.DistinguishedName });
                return true;
            }, default);
            var root = new AdOrgUnitNode { Name = "域根节点", Dn = _currentSession.Profile.EffectiveBaseDn };
            OuTree.Add(root);
            foreach (var node in all.OrderBy(o => o.Dn.Length))
            {
                var parent = FindNodeByDn(OuTree, node.Dn.Substring(node.Dn.IndexOf(',') + 1)) ?? root;
                parent.Children.Add(node);
            }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "连接页操作异常"); }
    }

    private AdOrgUnitNode? FindNodeByDn(IEnumerable<AdOrgUnitNode> nodes, string dn)
    {
        foreach (var node in nodes)
        {
            if (node.Dn.Equals(dn, StringComparison.OrdinalIgnoreCase)) return node;
            var found = FindNodeByDn(node.Children, dn);
            if (found != null) return found;
        }
        return null;
    }

    public int DashTotalUsers { get; private set; }
    public int DashActiveUsers { get; private set; }
    public int DashDisabledUsers { get; private set; }
    public int DashLockedUsers { get; private set; }
    public int DashTotalComputers { get; private set; }

    private int GetCount(LdapConnection conn, string baseDn, string filter)
    {
        var req = new SearchRequest(baseDn, filter, SearchScope.Subtree, "1.1");
        req.Controls.Add(new PageResultRequestControl(1000));
        int count = 0;
        while (true)
        {
            var resp = (SearchResponse)conn.SendRequest(req);
            count += resp.Entries.Count;
            var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
            if (page == null || page.Cookie.Length == 0) break;
            req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
        }
        return count;
    }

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

    private async Task CreateOuAsync()
    {
        if (_currentSession == null || SelectedOuNode == null || string.IsNullOrWhiteSpace(NewOuName)) return;

        var ouName = NewOuName.Trim();
        var targetDn = $"OU={ouName},{SelectedOuNode.Dn}";

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(
                _currentSession.Profile.Id,
                "CreateOu",
                targetDn,
                new() { ["OuName"] = ouName }),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("新建OU", ouName, "成功");
            NewOuName = "";
            await LoadOuTreeAsync();
        }
        else if (res.Simulated)
        {
            AddUiLog("新建OU", ouName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("新建OU", ouName, $"失败: {res.Message}");
            MessageBox.Show($"创建 OU 失败: {res.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task DeleteOuAsync()
    {
        if (_currentSession == null || SelectedOuNode == null) return;
        if (MessageBox.Show($"确定删除 {SelectedOuNode.Name} 吗？", "确认", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;

        var dn = SelectedOuNode.Dn;
        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(_currentSession.Profile.Id, "DeleteOu", dn, new()),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("删除OU", dn, "成功");
            await LoadOuTreeAsync();
        }
        else if (res.Simulated)
        {
            AddUiLog("删除OU", dn, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("删除OU", dn, $"失败: {res.Message}");
            MessageBox.Show($"删除 OU 失败: {res.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public async Task LoadOuObjectsAsync(AdOrgUnitNode node)
    {
        if (_currentSession == null) return;
        OuObjects.Clear();
        CurrentOuPath = node.Dn;
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(node.Dn, "(|(objectClass=user)(objectClass=computer)(objectClass=group))", SearchScope.OneLevel, "distinguishedName", "name", "objectClass", "sAMAccountName", "description", "employeeID", "mail", "userAccountControl");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var classes = entry.Attributes["objectClass"].GetValues(typeof(string)).Cast<string>();
                    var uac = entry.Attributes["userAccountControl"]?[0]?.ToString();
                    OuObjects.Add(new AdObjectNode
                    {
                        Type = classes.Contains("computer") ? "计算机" : (classes.Contains("group") ? "组" : "用户"),
                        Name = entry.Attributes["name"]?[0]?.ToString() ?? "",
                        Dn = entry.DistinguishedName,
                        SamAccountName = entry.Attributes["sAMAccountName"]?[0]?.ToString() ?? "",
                        Description = entry.Attributes["description"]?[0]?.ToString() ?? "",
                        EmployeeID = entry.Attributes["employeeID"]?[0]?.ToString() ?? "",
                        Email = entry.Attributes["mail"]?[0]?.ToString() ?? "",
                        Status = (uac != null && (int.Parse(uac) & 0x2) == 0) ? "正常" : "已禁用"
                    });
                }
                return true;
            }, default);
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "连接页操作异常"); }
    }

    public async Task ShowObjectPropertiesAsync(string dn)
    {
        if (_currentSession == null) return;
        try
        {
            string memberOfStr = "";
            await _currentSession.ExecuteAsync(conn =>
            {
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
                foreach (var g in memberOfStr.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var groupName = g.Split(',')[0].Replace("CN=", "");
                    sb.AppendLine($" - {groupName}");
                }
            }

            MessageBox.Show(sb.ToString(), "隶属组信息", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show($"读取组信息失败: {ex.Message}"); }
    }

    private async Task LoadSitesAsync()
    {
        if (_currentSession == null) return;
        Sites.Clear();
        SiteLinks.Clear();
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var rootReq = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "configurationNamingContext");
                var rootResp = (SearchResponse)conn.SendRequest(rootReq);
                var configNc = rootResp.Entries[0].Attributes["configurationNamingContext"]?[0]?.ToString();
                if (string.IsNullOrEmpty(configNc)) return false;
                var siteResp = (SearchResponse)conn.SendRequest(new SearchRequest($"CN=Sites,{configNc}", "(objectClass=site)", SearchScope.OneLevel, "distinguishedName", "cn", "description"));
                foreach (SearchResultEntry entry in siteResp.Entries)
                    Sites.Add(new AdSiteRecord
                    {
                        Dn = entry.DistinguishedName,
                        Name = entry.Attributes["cn"]?[0]?.ToString() ?? "",
                        Description = entry.Attributes["description"]?[0]?.ToString() ?? ""
                    });
                return true;
            }, default);
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "连接页操作异常"); }
    }

    private async Task LoadSiteSubnetsAsync()
    {
        var site = SelectedSite;
        var session = _currentSession;
        if (session == null || site == null) return;
        SelectedSiteSubnets.Clear();
        try
        {
            await session.ExecuteAsync(conn =>
            {
                var rootReq = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "configurationNamingContext");
                var rootResp = (SearchResponse)conn.SendRequest(rootReq);
                var configNc = rootResp.Entries[0].Attributes["configurationNamingContext"]?[0]?.ToString();
                if (string.IsNullOrEmpty(configNc)) return false;

                var req = new SearchRequest($"CN=Subnets,CN=Sites,{configNc}", "(objectClass=subnet)", SearchScope.OneLevel, "distinguishedName", "cn", "description", "siteObject");
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var siteObject = entry.Attributes["siteObject"]?[0]?.ToString() ?? "";
                    if (!string.Equals(siteObject, site.Dn, StringComparison.OrdinalIgnoreCase)) continue;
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
            AddLog("站点子网", site.Name, $"加载失败: {ex.Message}");
        }
    }

    public async Task AddSubnetToSiteAsync(AdSiteRecord site, string subnetName)
    {
        if (_currentSession == null || string.IsNullOrWhiteSpace(subnetName)) return;

        var name = subnetName.Trim();
        var targetDn = $"CN={name},{site.Dn}";

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(
                _currentSession.Profile.Id,
                "AddSubnet",
                targetDn,
                new() { ["SubnetName"] = name }),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("添加子网", name, "成功");
            await LoadSiteSubnetsAsync();
        }
        else if (res.Simulated)
        {
            AddUiLog("添加子网", name, $"演练模式拦截: {res.Message}");
        }
        else
        {
            AddUiLog("添加子网", name, $"失败: {res.Message}");
        }
    }
}