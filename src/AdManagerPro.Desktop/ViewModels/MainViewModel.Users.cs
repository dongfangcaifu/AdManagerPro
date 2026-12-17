using System;
using AdManagerPro.Core.Utils;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Tools.BitLocker;
using AdManagerPro.Core.Tools.DomainJoin;
using AdManagerPro.Core.Tools.EmployeeId;
using AdManagerPro.Core.Tools.PasswordExpiry;
using ClosedXML.Excel;
using Microsoft.Win32;

namespace AdManagerPro.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<UiUserRecord> Users { get; } = new();
    public List<UiUserRecord> SelectedUsersList { get; set; } = new();
    public ObservableCollection<ExpiringUser> ExpiringUsers { get; } = new();
    public ObservableCollection<DeletedObjectRecord> DeletedObjects { get; } = new();

    public ICommand SearchUsersCommand { get; private set; } = null!;
    public ICommand ExportUsersCommand { get; private set; } = null!;
    public ICommand DisableUserCommand { get; private set; } = null!;
    public ICommand UnlockUserCommand { get; private set; } = null!;
    public ICommand ResetPasswordCommand { get; private set; } = null!;
    public ICommand ImportExcelCommand { get; private set; } = null!;
    public ICommand MoveUserCommand { get; private set; } = null!;
    public ICommand LoadLockedUsersCommand { get; private set; } = null!;
    public ICommand ScanExpiryCommand { get; private set; } = null!;
    public ICommand ForcePasswordChangeCommand { get; private set; } = null!;
    public ICommand SetPasswordNeverExpiresCommand { get; private set; } = null!;
    public ICommand SetWorkstationsCommand { get; private set; } = null!;
    public ICommand MatchEmployeeIdCommand { get; private set; } = null!;
    public ICommand ExportBitLockerCommand { get; private set; } = null!;
    public ICommand JoinDomainCommand { get; private set; } = null!;
    public ICommand LoadRecycleBinCommand { get; private set; } = null!;
    public ICommand RestoreObjectCommand { get; private set; } = null!;

    private string _searchUserKeyword = "*";
    public string SearchUserKeyword 
    { 
        get => _searchUserKeyword; 
        set { _searchUserKeyword = value; OnPropertyChanged(); } 
    }

    private UiUserRecord? _selectedUser;
    public UiUserRecord? SelectedUser 
    { 
        get => _selectedUser; 
        set { _selectedUser = value; OnPropertyChanged(); } 
    }

    private string _expiryDays = "7";
    public string ExpiryDays 
    { 
        get => _expiryDays; 
        set { _expiryDays = value; OnPropertyChanged(); } 
    }

    private string _logonWorkstations = "";
    public string LogonWorkstations 
    { 
        get => _logonWorkstations; 
        set { _logonWorkstations = value; OnPropertyChanged(); } 
    }

    private string _targetOu = "OU=Sales,DC=iauto,DC=com";
    public string TargetOu 
    { 
        get => _targetOu; 
        set { _targetOu = value; OnPropertyChanged(); } 
    }

    private string _limitWorkstations = "";
    public string LimitWorkstations 
    { 
        get => _limitWorkstations; 
        set { _limitWorkstations = value; OnPropertyChanged(); } 
    }

    private DeletedObjectRecord? _selectedDeletedObject;
    public DeletedObjectRecord? SelectedDeletedObject 
    { 
        get => _selectedDeletedObject; 
        set { _selectedDeletedObject = value; OnPropertyChanged(); } 
    }

    private string _restoreTargetOu = "OU=Restored,DC=iauto,DC=com";
    public string RestoreTargetOu 
    { 
        get => _restoreTargetOu; 
        set { _restoreTargetOu = value; OnPropertyChanged(); } 
    }

    private void InitUserCommands()
    {
        SearchUsersCommand = new RelayCommand(async _ => await SearchUsersAsync());
        ExportUsersCommand = new RelayCommand(_ => ExportUsers());
        DisableUserCommand = new RelayCommand(async _ => await DisableUserAsync());
        UnlockUserCommand = new RelayCommand(async _ => await UnlockUserAsync());
        ResetPasswordCommand = new RelayCommand(async _ => await ResetPasswordAsync());
        ImportExcelCommand = new RelayCommand(async _ => await ImportExcelAsync());
        MoveUserCommand = new RelayCommand(async _ => await BatchMoveUsersAsync());
        LoadLockedUsersCommand = new RelayCommand(async _ => await LoadLockedUsersAsync());
        ScanExpiryCommand = new RelayCommand(async _ => await ScanExpiryAsync());
        ForcePasswordChangeCommand = new RelayCommand(async _ => await ForcePasswordChangeAsync());
        SetPasswordNeverExpiresCommand = new RelayCommand(async _ => await SetPasswordNeverExpiresAsync());
        SetWorkstationsCommand = new RelayCommand(async _ => await SetWorkstationsAsync());
        MatchEmployeeIdCommand = new RelayCommand(_ => MatchEmployeeId());
        ExportBitLockerCommand = new RelayCommand(async _ => await ExportBitLockerAsync());
        JoinDomainCommand = new RelayCommand(async _ => await JoinDomainAsync());
        LoadRecycleBinCommand = new RelayCommand(async _ => await LoadRecycleBinAsync());
        RestoreObjectCommand = new RelayCommand(async _ => await RestoreObjectAsync());
    }

    // 核心机制：遇到 LDAP 连接断开时，自动重连并重试一次
    // 只写 UI 日志，不写 SQLite（SQLite 由 OperationOrchestrator 统一记录）
    private void AddUiLog(string action, string target, string result)
    {
        AuditLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {action} | 目标: {target} | 结果: {result}");
        if (AuditLogs.Count > 100) AuditLogs.RemoveAt(100);
    }
    private async Task ExecuteWithRetryAsync(Func<LdapConnection, Task<bool>> action)
    {
        if (_currentSession == null) return;
        try
        {
            await _currentSession.ExecuteTaskAsync(action, default);
        }
        catch (Exception ex) when (ex.Message.Contains("000004DC") || ex.Message.Contains("successful bind"))
        {
            StatusText = "LDAP 连接已断开，正在自动重连...";
            await ConnectAsync();
            if (_currentSession != null)
            {
                await _currentSession.ExecuteTaskAsync(action, default);
            }
        }
    }

    private async Task SearchUsersAsync()
    {
        if (_currentSession == null) return;
        Users.Clear();
        StatusText = "正在查询用户...";

        try
        {
            await ExecuteWithRetryAsync(async conn =>
            {
                var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(&(objectClass=user)(sAMAccountName={LdapFilter.Escape(SearchUserKeyword)}*))", SearchScope.Subtree, "distinguishedName", "sAMAccountName", "displayName", "description", "employeeID", "mail", "pwdLastSet", "userAccountControl", "lastLogonTimestamp");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var uac = entry.Attributes["userAccountControl"]?[0]?.ToString();
                    Users.Add(new UiUserRecord
                    {
                        Dn = entry.DistinguishedName,
                        SamAccountName = entry.Attributes["sAMAccountName"]?[0]?.ToString() ?? "",
                        DisplayName = entry.Attributes["displayName"]?[0]?.ToString() ?? "",
                        Description = entry.Attributes["description"]?[0]?.ToString() ?? "",
                        EmployeeID = entry.Attributes["employeeID"]?[0]?.ToString() ?? "",
                        Email = entry.Attributes["mail"]?[0]?.ToString() ?? "",
                        PwdLastSet = ParseFileTime(entry.Attributes["pwdLastSet"]?[0]?.ToString()),
                        Status = (uac != null && (int.Parse(uac) & 0x2) == 0) ? "正常" : "已禁用",
                        LastLogon = ParseFileTime(entry.Attributes["lastLogonTimestamp"]?[0]?.ToString())
                    });
                }
                return true;
            });
            StatusText = $"查询完成，共找到 {Users.Count} 个用户。";
        }
        catch (Exception ex)
        {
            StatusText = $"查询用户失败: {ex.Message}";
        }
    }

    private async Task LoadLockedUsersAsync()
    {
        if (_currentSession == null) return;
        Users.Clear();
        StatusText = "正在查询被锁定用户...";
        try
        {
            await ExecuteWithRetryAsync(async conn =>
            {
                var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, "(&(objectClass=user)(lockoutTime>=1))", SearchScope.Subtree, "distinguishedName", "sAMAccountName", "displayName", "description", "employeeID", "mail", "pwdLastSet", "userAccountControl", "lastLogonTimestamp");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    Users.Add(new UiUserRecord
                    {
                        Dn = entry.DistinguishedName,
                        SamAccountName = entry.Attributes["sAMAccountName"]?[0]?.ToString() ?? "",
                        DisplayName = entry.Attributes["displayName"]?[0]?.ToString() ?? "",
                        Description = entry.Attributes["description"]?[0]?.ToString() ?? "",
                        EmployeeID = entry.Attributes["employeeID"]?[0]?.ToString() ?? "",
                        Email = entry.Attributes["mail"]?[0]?.ToString() ?? "",
                        PwdLastSet = ParseFileTime(entry.Attributes["pwdLastSet"]?[0]?.ToString()),
                        Status = "已锁定",
                        LastLogon = ParseFileTime(entry.Attributes["lastLogonTimestamp"]?[0]?.ToString())
                    });
                }
                return true;
            });
        }
        catch (Exception ex)
        {
            StatusText = $"查询锁定用户失败: {ex.Message}";
        }
    }

    private void ExportUsers()
    {
        if (Users.Count == 0) return;
        var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "Users.csv" };
        if (dialog.ShowDialog() == true)
        {
            using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8);
            sw.WriteLine("账号,显示名,描述,工号,邮箱,密码最后修改,状态,最后登录,DN");
            foreach (var u in Users)
            {
                sw.WriteLine($"{u.SamAccountName},{u.DisplayName},{u.Description},{u.EmployeeID},{u.Email},{u.PwdLastSet},{u.Status},{u.LastLogon},{u.Dn}");
            }
        }
    }

    private async Task ImportExcelAsync()
    {
        if (_currentSession == null) return;

        if (Simulate)
        {
            AddLog("导入用户", "Excel导入", "演练模式拦截");
            MessageBox.Show("当前处于演练模式，导入操作已拦截。", "演练拦截");
            return;
        }

        var dialog = new OpenFileDialog { Filter = "Excel|*.xlsx" };
        if (dialog.ShowDialog() != true) return;

        try
        {
            using var wb = new XLWorkbook(dialog.FileName);
            var ws = wb.Worksheet(1);
            int success = 0, fail = 0;
            _orchestrator.Simulate = Simulate;
            var rnd = new Random();

            foreach (var row in ws.RowsUsed().Skip(1))
            {
                var displayName = row.Cell(1).GetString().Trim();
                var sam = row.Cell(2).GetString().Trim();
                if (string.IsNullOrEmpty(sam)) continue;

                var newPwd = $"Aa1!{rnd.Next(1000, 9999)}";
                var targetDn = $"CN={displayName},{_currentSession.Profile.EffectiveBaseDn}";

                try
                {
                    var res = await _orchestrator.ExecuteAsync(
                        _currentSession.Profile,
                        new OperationRequest(
                            _currentSession.Profile.Id,
                            "ImportUser",
                            targetDn,
                            new()
                            {
                                ["Sam"] = sam,
                                ["DisplayName"] = displayName,
                                ["Pwd"] = newPwd,
                                ["DomainDns"] = _currentSession.Profile.DomainDns ?? ""
                            }),
                        default);

                    if (res.Success && !res.Simulated) success++;
                    else if (!res.Simulated)
                    {
                        fail++;
                        AddUiLog("导入用户", sam, $"失败: {res.Message}");
                    }
                }
                catch (Exception ex)
                {
                    fail++;
                    AddUiLog("导入用户", sam, $"失败: {ex.Message}");
                }
            }

            MessageBox.Show($"成功导入 {success} 个用户，失败 {fail} 个。系统已为其生成随机密码并要求首次登录修改。");
            _ = SearchUsersAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入失败: {ex.Message}");
        }
    }

    private async Task DisableUserAsync()
    {
        if (SelectedUser == null || _currentSession == null) return;
        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(_currentSession.Profile, new OperationRequest(_currentSession.Profile.Id, "DisableUser", SelectedUser.Dn, new()), default);
        if (res.Success && !res.Simulated)
        {
            SelectedUser.Status = "已禁用";
            AddUiLog("禁用用户", SelectedUser.SamAccountName, "成功");
        }
        else if (res.Simulated)
        {
            AddUiLog("禁用用户", SelectedUser.SamAccountName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("禁用用户", SelectedUser.SamAccountName, $"失败: {res.Message}");
        }
        StatusText = res.Message;
    }

    private async Task UnlockUserAsync()
    {
        if (SelectedUser == null || _currentSession == null) return;
        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(_currentSession.Profile, new OperationRequest(_currentSession.Profile.Id, "UnlockUser", SelectedUser.Dn, new()), default);
        if (res.Success && !res.Simulated)
        {
            SelectedUser.Status = "正常";
            AddUiLog("解锁用户", SelectedUser.SamAccountName, "成功");
        }
        else if (res.Simulated)
        {
            AddUiLog("解锁用户", SelectedUser.SamAccountName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("解锁用户", SelectedUser.SamAccountName, $"失败: {res.Message}");
        }
        StatusText = res.Message;
    }

    private async Task ResetPasswordAsync()
    {
        if (SelectedUser == null || _currentSession == null) return;

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(
                _currentSession.Profile.Id,
                "ResetPassword",
                SelectedUser.Dn,
                new() { ["NewPassword"] = "111111Aa" }),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("重置密码", SelectedUser.SamAccountName, "成功重置为 111111Aa 并要求下次改密");
            MessageBox.Show("密码已重置为 111111Aa，并要求下次登录修改。");
        }
        else if (res.Simulated)
        {
            AddUiLog("重置密码", SelectedUser.SamAccountName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("重置密码", SelectedUser.SamAccountName, $"失败: {res.Message}");
            MessageBox.Show($"重置失败: {res.Message}");
        }
        StatusText = res.Message;
    }

    private async Task BatchMoveUsersAsync()
    {
        if (SelectedUsersList.Count == 0 || _currentSession == null)
        {
            MessageBox.Show("请先在列表中选中用户。");
            return;
        }

        if (Simulate)
        {
            AddLog("批量移动用户", TargetOu, "演练模式拦截");
            MessageBox.Show("当前处于演练模式，移动操作已拦截。", "演练拦截");
            return;
        }

        _orchestrator.Simulate = Simulate;
        int success = 0, fail = 0;
        StatusText = "正在批量移动用户...";

        foreach (var user in SelectedUsersList.ToList())
        {
            var req = new OperationRequest(
                _currentSession.Profile.Id,
                "MoveUser",
                user.Dn,
                new() { ["TargetOu"] = TargetOu });
            var res = await _orchestrator.ExecuteAsync(_currentSession.Profile, req, default);
            if (res.Success && !res.Simulated) success++;
            else if (!res.Simulated) { fail++; AddUiLog("移动用户", user.SamAccountName, $"失败: {res.Message}"); }
        }

        StatusText = $"移动完成：成功 {success} 个，失败 {fail} 个";
        AddUiLog("批量移动用户", TargetOu, $"成功 {success} 个，失败 {fail} 个");
        MessageBox.Show(StatusText, "操作完成");
        _ = SearchUsersAsync();
    }

    private async Task ScanExpiryAsync()
    {
        if (_currentSession == null) return;
        ExpiringUsers.Clear();
        if (!int.TryParse(ExpiryDays, out int days)) days = 7;
        var list = await new PasswordExpiryService(_sessions).QueryExpiringAsync(_currentSession.Profile, days, default);
        foreach (var u in list) ExpiringUsers.Add(u);
        StatusText = $"发现 {ExpiringUsers.Count} 个账号";
    }

    private async Task ForcePasswordChangeAsync()
    {
        if (SelectedUser == null || _currentSession == null) return;
        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(_currentSession.Profile.Id, "ForcePasswordChange", SelectedUser.Dn, new()),
            default);
        if (res.Success && !res.Simulated)
        {
            AddUiLog("强制改密", SelectedUser.SamAccountName, "成功");
            MessageBox.Show("已强制该用户下次登录时必须修改密码。");
        }
        else if (res.Simulated)
        {
            AddUiLog("强制改密", SelectedUser.SamAccountName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("强制改密", SelectedUser.SamAccountName, $"失败: {res.Message}");
            MessageBox.Show($"操作失败: {res.Message}");
        }
        StatusText = res.Message;
    }

    private async Task SetPasswordNeverExpiresAsync()
    {
        if (SelectedUser == null || _currentSession == null) return;
        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(_currentSession.Profile.Id, "SetPasswordNeverExpires", SelectedUser.Dn, new()),
            default);
        if (res.Success && !res.Simulated)
        {
            AddUiLog("密码永不过期", SelectedUser.SamAccountName, "成功");
            MessageBox.Show("已设置该用户密码永不过期。");
        }
        else if (res.Simulated)
        {
            AddUiLog("密码永不过期", SelectedUser.SamAccountName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("密码永不过期", SelectedUser.SamAccountName, $"失败: {res.Message}");
            MessageBox.Show($"操作失败: {res.Message}");
        }
        StatusText = res.Message;
    }

    private async Task SetWorkstationsAsync()
    {
        if (SelectedUser == null || _currentSession == null) return;
        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(
                _currentSession.Profile.Id,
                "SetWorkstations",
                SelectedUser.Dn,
                new() { ["Workstations"] = LogonWorkstations ?? "" }),
            default);
        if (res.Success && !res.Simulated)
        {
            AddUiLog("登录主机限制", SelectedUser.SamAccountName, "成功");
        }
        else if (res.Simulated)
        {
            AddUiLog("登录主机限制", SelectedUser.SamAccountName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("登录主机限制", SelectedUser.SamAccountName, $"失败: {res.Message}");
            MessageBox.Show($"应用限制失败: {res.Message}");
        }
        StatusText = res.Message;
    }

    private void MatchEmployeeId()
    {
        if (_currentSession == null) return;
        var dialog = new OpenFileDialog { Filter = "Excel|*.xlsx" };
        if (dialog.ShowDialog() != true) return;
        var matcher = new EmployeeIdMatcher(_sessions);
        Task.Run(async () =>
        {
            var rows = await matcher.MatchAsync(_currentSession.Profile, dialog.FileName, default);
            Application.Current.Dispatcher.Invoke(() =>
            {
                var validRows = rows.Where(r => r.MatchedDn != null).ToList();
                if (validRows.Count == 0) return;
                if (MessageBox.Show($"匹配成功 {validRows.Count} 个，是否写回？", "确认", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    Task.Run(async () =>
                    {
                        var res = await matcher.WriteBackAsync(_currentSession.Profile, validRows, default);
                        Application.Current.Dispatcher.Invoke(() => MessageBox.Show(res.Message));
                    });
                }
            });
        });
    }

    private async Task ExportBitLockerAsync()
    {
        if (_currentSession == null) return;
        var (keys, _) = await new BitLockerKeyExporter(_sessions).ExportAsync(_currentSession.Profile, null, default);
        if (keys.Count == 0)
        {
            MessageBox.Show("未找到任何 BitLocker 密钥。");
            return;
        }
        var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "BitLockerKeys.csv" };
        if (dialog.ShowDialog() == true)
        {
            using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8);
            sw.WriteLine("计算机名,恢复密码");
            foreach (var k in keys)
            {
                sw.WriteLine($"{k.ComputerName},{k.RecoveryPassword}");
            }
        }
    }

    private async Task JoinDomainAsync()
    {
        if (string.IsNullOrWhiteSpace(DomainDns)) return;
        if (MessageBox.Show("确定要将本机加入当前域吗？", "确认", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            var (success, message) = await new DomainJoinService().JoinAsync(BuildProfile(), Username, Password, null, default);
            MessageBox.Show(message);
        }
    }

    public async Task CreateUserInOuAsync(AdOrgUnitNode parentOu, string sn, string givenName, string sam, string pwd, bool mustChangePwd, bool pwdNeverExpires, bool cantChangePwd, string desc, string mail, string empId)
    {
        if (_currentSession == null) return;

        var cn = $"{givenName} {sn}".Trim();
        var targetDn = $"CN={cn},{parentOu.Dn}";

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(
                _currentSession.Profile.Id,
                "CreateUser",
                targetDn,
                new()
                {
                    ["ParentOuDn"] = parentOu.Dn,
                    ["Sn"] = sn,
                    ["GivenName"] = givenName,
                    ["Sam"] = sam,
                    ["Pwd"] = pwd,
                    ["MustChangePwd"] = mustChangePwd ? "true" : "false",
                    ["PwdNeverExpires"] = pwdNeverExpires ? "true" : "false",
                    ["CantChangePwd"] = cantChangePwd ? "true" : "false",
                    ["Desc"] = desc ?? "",
                    ["Mail"] = mail ?? "",
                    ["EmpId"] = empId ?? "",
                    ["DomainDns"] = _currentSession.Profile.DomainDns ?? ""
                }),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("新建用户", sam, "成功创建");
            StatusText = $"成功创建用户: {sam}";
            MessageBox.Show($"用户 {cn} 已创建成功！", "成功");
            await LoadOuObjectsAsync(parentOu);
        }
        else if (res.Simulated)
        {
            AddUiLog("新建用户", sam, $"演练模式拦截: {res.Message}");
            StatusText = res.Message;
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("新建用户", sam, $"失败: {res.Message}");
            StatusText = $"创建用户失败: {res.Message}";
            MessageBox.Show($"创建失败: {res.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public async Task UpdateUserAttributesAsync(UiUserRecord user, string description, string employeeId, string email)
    {
        if (_currentSession == null) return;
        _orchestrator.Simulate = Simulate;

        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(
                _currentSession.Profile.Id,
                "UpdateUserAttributes",
                user.Dn,
                new()
                {
                    ["Attr.description"] = description ?? "",
                    ["Attr.employeeID"] = employeeId ?? "",
                    ["Attr.mail"] = email ?? ""
                }),
            default);

        if (res.Success && !res.Simulated)
        {
            user.Description = description ?? "";
            user.EmployeeID = employeeId ?? "";
            user.Email = email ?? "";
            _ = SearchUsersAsync();
            StatusText = $"用户 {user.SamAccountName} 属性已更新";
            AddUiLog("修改用户属性", user.SamAccountName, "成功");
        }
        else if (res.Simulated)
        {
            AddUiLog("修改用户属性", user.SamAccountName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
            StatusText = res.Message;
        }
        else
        {
            StatusText = $"更新属性失败: {res.Message}";
            AddUiLog("修改用户属性", user.SamAccountName, $"失败: {res.Message}");
            MessageBox.Show($"更新失败: {res.Message}");
        }
    }

    public async Task LimitUserWorkstationsAsync()
    {
        if (SelectedUsersList.Count == 0 || _currentSession == null)
        {
            MessageBox.Show("请先选中用户。");
            return;
        }

        if (Simulate)
        {
            AddLog("限制登录主机", "批量", "演练模式拦截");
            MessageBox.Show("当前处于演练模式，登录限制操作已拦截。", "演练拦截");
            return;
        }

        var workstations = (LimitWorkstations ?? "").Trim();
        _orchestrator.Simulate = Simulate;
        int success = 0, fail = 0;

        foreach (var user in SelectedUsersList.ToList())
        {
            var res = await _orchestrator.ExecuteAsync(
                _currentSession.Profile,
                new OperationRequest(
                    _currentSession.Profile.Id,
                    "SetWorkstations",
                    user.Dn,
                    new() { ["Workstations"] = workstations }),
                default);
            if (res.Success && !res.Simulated) success++;
            else if (!res.Simulated) { fail++; AddUiLog("限制登录主机", user.SamAccountName, $"失败: {res.Message}"); }
        }

        StatusText = $"已应用登录限制：成功 {success} 个，失败 {fail} 个";
        AddUiLog("限制登录主机", "批量", $"成功 {success} 个，失败 {fail} 个");
        MessageBox.Show(StatusText);
    }

    private async Task LoadRecycleBinAsync()
    {
        if (_currentSession == null) return;
        DeletedObjects.Clear();
        var baseDn = _currentSession.Profile.EffectiveBaseDn;
        try
        {
            await _currentSession.ExecuteAsync(conn =>
            {
                var req = new SearchRequest($"CN=Deleted Objects,{baseDn}", "(isDeleted=TRUE)", SearchScope.Subtree, "distinguishedName", "name", "objectClass", "whenChanged");
                req.Controls.Add(new PageResultRequestControl(1000));
                req.Controls.Add(new ShowDeletedControl());
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var classes = entry.Attributes["objectClass"].GetValues(typeof(string)).Cast<string>();
                    DeletedObjects.Add(new DeletedObjectRecord
                    {
                        Name = entry.Attributes["name"]?[0]?.ToString() ?? "",
                        Type = classes.Contains("user") ? "用户" : "计算机",
                        Dn = entry.DistinguishedName,
                        WhenChanged = entry.Attributes["whenChanged"]?[0]?.ToString() ?? ""
                    });
                }
                return true;
            }, default);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"读取回收站失败: {ex.Message}");
        }
    }

    private async Task RestoreObjectAsync()
    {
        if (SelectedDeletedObject == null || _currentSession == null)
        {
            MessageBox.Show("请选中对象。");
            return;
        }
        var obj = SelectedDeletedObject;
        var leafCn = $"CN={obj.Name}_{DateTime.Now:HHmmss}";
        var newDn = $"{leafCn},{RestoreTargetOu}";

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            _currentSession.Profile,
            new OperationRequest(
                _currentSession.Profile.Id,
                "RestoreObject",
                obj.Dn,
                new()
                {
                    ["RestoreTargetOu"] = RestoreTargetOu,
                    ["LeafCn"] = leafCn
                }),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("RestoreObject", obj.Name, $"restored to {newDn}");
            MessageBox.Show($"Restore succeeded: {newDn}");
            await LoadRecycleBinAsync();
        }
        else if (res.Simulated)
        {
            AddUiLog("RestoreObject", obj.Name, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("RestoreObject", obj.Name, $"failed: {res.Message}");
            MessageBox.Show($"Restore failed: {res.Message}");
        }
        StatusText = res.Message;
    }

    public async Task BatchUpdateAttributesAsync(string excelPath)
    {
        if (_currentSession == null) return;
        if (Simulate)
        {
            AddLog("批量属性编辑", "Excel导入", "演练模式拦截");
            MessageBox.Show("演练模式：批量更新已拦截。");
            return;
        }

        try
        {
            using var wb = new XLWorkbook(excelPath);
            var ws = wb.Worksheet(1);
            var headers = ws.Row(1).CellsUsed().Select(c => c.GetString().Trim()).ToList();
            int samIdx = headers.IndexOf("sAMAccountName") + 1;

            if (samIdx == 0)
            {
                MessageBox.Show("Excel 文件中缺少必须的 'sAMAccountName' 列。", "格式错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int success = 0, fail = 0;
            StatusText = "正在批量更新用户属性...";
            _orchestrator.Simulate = Simulate;

            foreach (var row in ws.RowsUsed().Skip(1))
            {
                var sam = row.Cell(samIdx).GetString().Trim();
                if (string.IsNullOrEmpty(sam)) continue;

                try
                {
                    var dn = await _currentSession.ExecuteAsync(conn =>
                    {
                        var searchResp = (SearchResponse)conn.SendRequest(new SearchRequest(
                            _currentSession.Profile.EffectiveBaseDn,
                            $"(sAMAccountName={LdapFilter.Escape(sam)})",
                            SearchScope.Subtree, "distinguishedName"));
                        return searchResp.Entries.Count > 0 ? searchResp.Entries[0].DistinguishedName : "";
                    }, default);

                    if (string.IsNullOrEmpty(dn))
                    {
                        fail++;
                        AddUiLog("批量属性编辑", sam, "失败: 未找到对象");
                        continue;
                    }

                    var parameters = new Dictionary<string, string>();
                    void AddAttr(string col, string ldapAttr)
                    {
                        int idx = headers.IndexOf(col) + 1;
                        if (idx > 0)
                            parameters[$"Attr.{ldapAttr}"] = row.Cell(idx).GetString().Trim();
                    }
                    AddAttr("department", "department");
                    AddAttr("title", "title");
                    AddAttr("telephoneNumber", "telephoneNumber");
                    AddAttr("mail", "mail");

                    var res = await _orchestrator.ExecuteAsync(
                        _currentSession.Profile,
                        new OperationRequest(_currentSession.Profile.Id, "UpdateUserAttributes", dn, parameters),
                        default);
                    if (res.Success && !res.Simulated) success++;
                    else fail++;
                }
                catch (Exception ex)
                {
                    fail++;
                    AddUiLog("批量属性编辑", sam, $"失败: {ex.Message}");
                }
            }

            StatusText = $"批量更新完成：成功 {success}，失败 {fail}";
            AddUiLog("批量属性编辑", "Excel导入", $"成功 {success} 个，失败 {fail} 个");
            MessageBox.Show(StatusText, "执行完毕", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText = "批量更新发生异常";
            MessageBox.Show($"批量更新失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}