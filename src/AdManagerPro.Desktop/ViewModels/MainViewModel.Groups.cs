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
    public ObservableCollection<UiGroupRecord> Groups { get; } = new();
    public ObservableCollection<UiMemberRecord> GroupMembers { get; } = new();

    public ICommand SearchGroupsCommand { get; private set; } = null!;
    public ICommand AddMemberCommand { get; private set; } = null!;
    public ICommand BatchAddMemberCommand { get; private set; } = null!;
    public ICommand RemoveMemberCommand { get; private set; } = null!;
    public ICommand ExportGroupMembersCommand { get; private set; } = null!;
    public ICommand SyncDynamicGroupCommand { get; private set; } = null!;

    private string _searchGroupKeyword = "*";
    public string SearchGroupKeyword { get => _searchGroupKeyword; set { _searchGroupKeyword = value; OnPropertyChanged(); } }

    private UiGroupRecord? _selectedGroup;
    public UiGroupRecord? SelectedGroup { get => _selectedGroup; set { _selectedGroup = value; OnPropertyChanged(); _ = LoadGroupMembersAsync(); } }

    private string _newMemberKeyword = "";
    public string NewMemberKeyword { get => _newMemberKeyword; set { _newMemberKeyword = value; OnPropertyChanged(); } }

    private string _batchMemberKeywords = "";
    public string BatchMemberKeywords { get => _batchMemberKeywords; set { _batchMemberKeywords = value; OnPropertyChanged(); } }

    private UiMemberRecord? _selectedMember;
    public UiMemberRecord? SelectedMember { get => _selectedMember; set { _selectedMember = value; OnPropertyChanged(); } }

    private string _dynamicGroupFilter = "(&(objectClass=user)(department=Sales))";
    public string DynamicGroupFilter { get => _dynamicGroupFilter; set { _dynamicGroupFilter = value; OnPropertyChanged(); } }

    private string _memberPrefix = "";
    public string MemberPrefix
    {
        get => _memberPrefix;
        set { _memberPrefix = value ?? ""; OnPropertyChanged(); }
    }

    private string _memberSuffix = "";
    public string MemberSuffix
    {
        get => _memberSuffix;
        set { _memberSuffix = value ?? ""; OnPropertyChanged(); }
    }

    private void InitGroupCommands()
    {
        SearchGroupsCommand = new RelayCommand(async _ => await SearchGroupsAsync());
        AddMemberCommand = new RelayCommand(async _ => await AddMemberAsync());
        BatchAddMemberCommand = new RelayCommand(async _ => await BatchAddMemberAsync());
        RemoveMemberCommand = new RelayCommand(async _ => await RemoveMemberAsync());
        ExportGroupMembersCommand = new RelayCommand(_ => ExportGroupMembers());
        SyncDynamicGroupCommand = new RelayCommand(async _ => await SyncDynamicGroupAsync());
    }

    private List<string> BuildMemberCandidates(string keyword)
    {
        var bases = new List<string>();
        var raw = keyword.Trim();
        if (string.IsNullOrEmpty(raw)) return bases;

        var backslashIndex = raw.LastIndexOf('\\');
        if (backslashIndex >= 0 && backslashIndex < raw.Length - 1)
            bases.Add(raw.Substring(backslashIndex + 1));

        var atIndex = raw.IndexOf('@');
        if (atIndex > 0)
            bases.Add(raw.Substring(0, atIndex));

        bases.Add(raw);

        var expanded = new List<string>();
        foreach (var b in bases.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(b))
            {
                expanded.Add(b);
                if (!string.IsNullOrEmpty(MemberPrefix))
                    expanded.Add(MemberPrefix + b);
                if (!string.IsNullOrEmpty(MemberSuffix))
                    expanded.Add(b + MemberSuffix);
            }
        }
        return expanded.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<string?> FindMemberDnAsync(string keyword)
    {
        var session = _currentSession;
        if (session == null) return null;

        var candidates = BuildMemberCandidates(keyword);
        if (candidates.Count == 0) return null;

        foreach (var c in candidates)
        {
            try
            {
                string? found = null;
                var escaped = LdapFilter.Escape(c);

                await session.ExecuteAsync(conn =>
                {
                    var req = new SearchRequest(
                        session.Profile.EffectiveBaseDn,
                        $"(&(|(objectClass=user)(objectClass=computer))(|(sAMAccountName={escaped})(name={escaped})))",
                        SearchScope.Subtree,
                        "distinguishedName");
                    var resp = (SearchResponse)conn.SendRequest(req);
                    if (resp.Entries.Count > 0)
                    {
                        found = resp.Entries[0].DistinguishedName;
                        return true;
                    }
                    return false;
                }, default);

                if (!string.IsNullOrEmpty(found))
                    return found;
            }
            catch (Exception ex)
            {
                AddUiLog("查找成员候选", c, $"查询异常: {ex.Message}");
            }
        }

        return null;
    }

    public async Task CreateGroupInOuAsync(AdOrgUnitNode parentOu, string groupName)
    {
        var session = _currentSession;
        if (session == null) return;

        var targetDn = $"CN={groupName},{parentOu.Dn}";
        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            session.Profile,
            new OperationRequest(
                session.Profile.Id,
                "CreateGroup",
                targetDn,
                new() { ["GroupName"] = groupName }),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("新建组", groupName, "成功");
            StatusText = $"成功创建组: {groupName}";
            MessageBox.Show($"组 {groupName} 已创建成功！", "成功");
            await LoadOuObjectsAsync(parentOu);
        }
        else if (res.Simulated)
        {
            AddUiLog("新建组", groupName, $"演练模式拦截: {res.Message}");
            MessageBox.Show($"演练模式：{res.Message}", "演练拦截");
        }
        else
        {
            AddUiLog("新建组", groupName, $"失败: {res.Message}");
            StatusText = $"创建组失败: {res.Message}";
            MessageBox.Show($"创建失败: {res.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task SearchGroupsAsync()
    {
        var session = _currentSession;
        if (session == null) return;
        Groups.Clear();
        try
        {
            await session.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(
                    session.Profile.EffectiveBaseDn,
                    $"(&(objectClass=group)(cn={LdapFilter.Escape(SearchGroupKeyword)}*))",
                    SearchScope.Subtree, "distinguishedName", "cn");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                    Groups.Add(new UiGroupRecord
                    {
                        Dn = entry.DistinguishedName,
                        Name = entry.Attributes["cn"]?[0]?.ToString() ?? ""
                    });
                return true;
            }, default);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "查询组失败");
        }
    }

            private async Task LoadGroupMembersAsync()
    {
        var group = SelectedGroup;
        var session = _currentSession;
        if (group == null || session == null) return;
        var groupDn = group.Dn;

        GroupMembers.Clear();
        try
        {
            List<string> dns = new();
            await session.ExecuteAsync(conn =>
            {
                var resp = (SearchResponse)conn.SendRequest(new SearchRequest(
                    groupDn, "(objectClass=*)", SearchScope.Base, "member"));
                if (resp.Entries[0].Attributes["member"] != null)
                    foreach (var m in resp.Entries[0].Attributes["member"].GetValues(typeof(string)))
                        dns.Add(m.ToString()!);
                return true;
            }, default);

            foreach (var dn in dns)
            {
                try
                {
                    await session.ExecuteAsync(conn =>
                    {
                        var resp = (SearchResponse)conn.SendRequest(new SearchRequest(
                            dn, "(objectClass=*)", SearchScope.Base,
                            "userAccountControl", "sAMAccountName", "employeeID", "mail", "displayName"));
                        var entry = resp.Entries.Count > 0 ? resp.Entries[0] : null;
                        string uac = entry?.Attributes["userAccountControl"]?[0]?.ToString() ?? "0";
                        string sam = entry?.Attributes["sAMAccountName"]?[0]?.ToString() ?? "";
                        string emp = entry?.Attributes["employeeID"]?[0]?.ToString() ?? "";
                        string mail = entry?.Attributes["mail"]?[0]?.ToString() ?? "";
                        string displayName = entry?.Attributes["displayName"]?[0]?.ToString() ?? "";
                        bool isEnabled = (int.Parse(uac) & 0x2) == 0;
                        GroupMembers.Add(new UiMemberRecord
                        {
                            Dn = dn,
                            Name = string.IsNullOrWhiteSpace(displayName) ? dn.Split(',')[0].Replace("CN=", "") : displayName,
                            Type = dn.Contains("CN=Computers") ? "计算机" : "用户",
                            IsEnabled = isEnabled,
                            Status = isEnabled ? "正常" : "已禁用",
                            SamAccountName = sam,
                            EmployeeID = emp,
                            Email = mail
                        });
                        return true;
                    }, default);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "读取组成员属性失败 dn={Dn}");
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "加载组成员失败");
        }
    }

            private void ExportGroupMembers()
    {
        var group = SelectedGroup;
        if (group == null || GroupMembers.Count == 0) return;
        var enabled = GroupMembers.Where(m => m.IsEnabled).ToList();
        var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"{group.Name}.csv" };
        if (dialog.ShowDialog() == true)
        {
            string Esc(string? s)
            {
                if (string.IsNullOrEmpty(s)) return "";
                if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
                    return "\"" + s.Replace("\"", "\"\"") + "\"";
                return s;
            }

            using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8);
            sw.WriteLine("工号,姓名,账号,邮箱");
            foreach (var m in enabled)
            {
                sw.WriteLine($"{Esc(m.EmployeeID)},{Esc(m.Name)},{Esc(m.SamAccountName)},{Esc(m.Email)}");
            }
        }
    }

    private async Task AddMemberAsync()
    {
        var group = SelectedGroup;
        var session = _currentSession;
        if (group == null || session == null || string.IsNullOrWhiteSpace(NewMemberKeyword)) return;

        var kw = NewMemberKeyword.Trim();
        var groupName = group.Name;
        var groupDn = group.Dn;

        try
        {
            var target = await FindMemberDnAsync(kw);
            if (target == null)
            {
                var msg = $"未找到匹配对象: {kw}";
                AddUiLog("添加组成员", $"{groupName} <- {kw}", msg);
                _auditStore.Append("ModifyGroupMember", groupDn, msg, session.CurrentDc ?? "", Simulate);
                return;
            }

            _orchestrator.Simulate = Simulate;
            var res = await _orchestrator.ExecuteAsync(
                session.Profile,
                new OperationRequest(
                    session.Profile.Id,
                    "ModifyGroupMember",
                    groupDn,
                    new() { ["Action"] = "Add", ["MemberDn"] = target }),
                default);

            if (res.Success && !res.Simulated)
            {
                AddUiLog("添加组成员", $"{groupName} <- {kw}", "成功");
                await LoadGroupMembersAsync();
            }
            else if (res.Simulated)
            {
                AddUiLog("添加组成员", $"{groupName} <- {kw}", $"演练模式拦截: {res.Message}");
            }
            else
            {
                AddUiLog("添加组成员", $"{groupName} <- {kw}", $"失败: {res.Message}");
            }
        }
        catch (Exception ex)
        {
            AddUiLog("添加组成员", $"{groupName} <- {kw}", $"异常: {ex.Message}");
        }
    }

    private async Task BatchAddMemberAsync()
    {
        var group = SelectedGroup;
        var session = _currentSession;
        if (group == null || session == null) return;

        var groupName = group.Name;
        var groupDn = group.Dn;

        var kws = BatchMemberKeywords.Split(new[] { '\r', '\n', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        int success = 0, fail = 0;
        _orchestrator.Simulate = Simulate;

        foreach (var raw in kws)
        {
            var kw = raw.Trim();
            if (string.IsNullOrEmpty(kw)) continue;

            try
            {
                var target = await FindMemberDnAsync(kw);
                if (target == null)
                {
                    fail++;
                    var msg = $"未找到匹配对象: {kw}";
                    AddUiLog("批量添加组成员", $"{groupName} <- {kw}", msg);
                    _auditStore.Append("ModifyGroupMember", groupDn, msg, session.CurrentDc ?? "", Simulate);
                    continue;
                }

                var res = await _orchestrator.ExecuteAsync(
                    session.Profile,
                    new OperationRequest(
                        session.Profile.Id,
                        "ModifyGroupMember",
                        groupDn,
                        new() { ["Action"] = "Add", ["MemberDn"] = target }),
                    default);

                if (res.Success && !res.Simulated) success++;
                else if (!res.Simulated)
                {
                    fail++;
                    AddUiLog("批量添加组成员", $"{groupName} <- {kw}", $"失败: {res.Message}");
                }
            }
            catch (Exception ex)
            {
                fail++;
                AddUiLog("批量添加组成员", $"{groupName} <- {kw}", $"异常: {ex.Message}");
            }
        }

        MessageBox.Show($"成功 {success}，失败 {fail}");
        AddUiLog("批量添加组成员", groupName, $"成功 {success}，失败 {fail}");
        BatchMemberKeywords = "";
        await LoadGroupMembersAsync();
    }

    private async Task RemoveMemberAsync()
    {
        var group = SelectedGroup;
        var member = SelectedMember;
        var session = _currentSession;
        if (group == null || member == null || session == null) return;

        var groupName = group.Name;
        var memberName = member.Name;
        var groupDn = group.Dn;
        var memberDn = member.Dn;

        if (MessageBox.Show($"确定将 {memberName} 从组 {groupName} 移除吗？", "确认移除",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _orchestrator.Simulate = Simulate;
        var res = await _orchestrator.ExecuteAsync(
            session.Profile,
            new OperationRequest(
                session.Profile.Id,
                "ModifyGroupMember",
                groupDn,
                new() { ["Action"] = "Remove", ["MemberDn"] = memberDn }),
            default);

        if (res.Success && !res.Simulated)
        {
            AddUiLog("移除组成员", $"{groupName} - {memberName}", "成功");
            await LoadGroupMembersAsync();
        }
        else if (res.Simulated)
        {
            AddUiLog("移除组成员", $"{groupName} - {memberName}", $"演练模式拦截: {res.Message}");
        }
        else
        {
            AddUiLog("移除组成员", $"{groupName} - {memberName}", $"失败: {res.Message}");
        }
    }

    private async Task SyncDynamicGroupAsync()
    {
        var group = SelectedGroup;
        var session = _currentSession;
        if (group == null || session == null)
        {
            MessageBox.Show("请先选择目标组并连接域控。");
            return;
        }
        if (string.IsNullOrWhiteSpace(DynamicGroupFilter)) return;

        var groupName = group.Name;
        var groupDn = group.Dn;

        StatusText = "正在根据规则同步组成员...";
        try
        {
            var targetDns = new List<string>();
            await session.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(
                    session.Profile.EffectiveBaseDn,
                    DynamicGroupFilter, SearchScope.Subtree, "distinguishedName");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                    targetDns.Add(entry.DistinguishedName);
                return true;
            }, default);

            if (targetDns.Count == 0)
            {
                StatusText = "未找到符合过滤条件的对象";
                return;
            }

            _orchestrator.Simulate = Simulate;
            int success = 0, fail = 0;
            foreach (var dn in targetDns)
            {
                try
                {
                    var res = await _orchestrator.ExecuteAsync(
                        session.Profile,
                        new OperationRequest(
                            session.Profile.Id,
                            "ModifyGroupMember",
                            groupDn,
                            new() { ["Action"] = "Add", ["MemberDn"] = dn }),
                        default);

                    if (res.Success && !res.Simulated) success++;
                    else if (!res.Simulated) fail++;
                }
                catch { fail++; }
            }

            StatusText = $"动态组同步完成：成功 {success}，失败 {fail}";
            AddUiLog("动态组同步", groupName,
                $"依据过滤条件 '{DynamicGroupFilter}'，成功 {success}，失败 {fail}");
            await LoadGroupMembersAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"同步失败: {ex.Message}";
        }
    }
}