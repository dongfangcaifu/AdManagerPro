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

    private void InitGroupCommands()
    {
        SearchGroupsCommand = new RelayCommand(async _ => await SearchGroupsAsync());
        AddMemberCommand = new RelayCommand(async _ => await AddMemberAsync());
        BatchAddMemberCommand = new RelayCommand(async _ => await BatchAddMemberAsync());
        RemoveMemberCommand = new RelayCommand(async _ => await RemoveMemberAsync());
        ExportGroupMembersCommand = new RelayCommand(_ => ExportGroupMembers());
        SyncDynamicGroupCommand = new RelayCommand(async _ => await SyncDynamicGroupAsync());
    }

    public async Task CreateGroupInOuAsync(AdOrgUnitNode parentOu, string groupName)
    {
        if (_currentSession == null || Simulate) return;
        try
        {
            var targetDn = $"CN={groupName},{parentOu.Dn}";
            await _currentSession.ExecuteAsync(conn =>
            {
                conn.SendRequest(new AddRequest(targetDn, new DirectoryAttribute[]
                {
                    new DirectoryAttribute("objectClass", "group"),
                    new DirectoryAttribute("cn", groupName),
                    new DirectoryAttribute("sAMAccountName", groupName),
                    new DirectoryAttribute("groupType", "-2147483646")
                }));
                return true;
            }, default);
            StatusText = $"成功创建组: {groupName}";
            AddLog("新建组", groupName, "成功");
            MessageBox.Show($"组 {groupName} 已创建成功！", "成功");
            await LoadOuObjectsAsync(parentOu);
        }
        catch (Exception ex) { StatusText = $"创建组失败: {ex.Message}"; MessageBox.Show($"创建失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async Task SearchGroupsAsync() { if (_currentSession == null) return; Groups.Clear(); try { await _currentSession.ExecuteAsync(conn => { var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(&(objectClass=group)(cn={SearchGroupKeyword}*))", SearchScope.Subtree, "distinguishedName", "cn"); req.Controls.Add(new PageResultRequestControl(1000)); var resp = (SearchResponse)conn.SendRequest(req); foreach (SearchResultEntry entry in resp.Entries) Groups.Add(new UiGroupRecord { Dn = entry.DistinguishedName, Name = entry.Attributes["cn"]?[0]?.ToString() ?? "" }); return true; }, default); } catch { } }
    private async Task LoadGroupMembersAsync() { if (SelectedGroup == null || _currentSession == null) return; GroupMembers.Clear(); try { List<string> dns = new(); await _currentSession.ExecuteAsync(conn => { var resp = (SearchResponse)conn.SendRequest(new SearchRequest(SelectedGroup.Dn, "(objectClass=*)", SearchScope.Base, "member")); if (resp.Entries[0].Attributes["member"] != null) foreach (var m in resp.Entries[0].Attributes["member"].GetValues(typeof(string))) dns.Add(m.ToString()!); return true; }, default); foreach (var dn in dns) { try { await _currentSession.ExecuteAsync(conn => { var resp = (SearchResponse)conn.SendRequest(new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "userAccountControl")); string uac = resp.Entries.Count > 0 && resp.Entries[0].Attributes["userAccountControl"] != null ? resp.Entries[0].Attributes["userAccountControl"][0]?.ToString() ?? "0" : "0"; bool isEnabled = (int.Parse(uac) & 0x2) == 0; GroupMembers.Add(new UiMemberRecord { Dn = dn, Name = dn.Split(',')[0].Replace("CN=", ""), Type = dn.Contains("CN=Computers") ? "计算机" : "用户", IsEnabled = isEnabled, Status = isEnabled ? "正常" : "已禁用" }); return true; }, default); } catch { } } } catch { } }
    private void ExportGroupMembers() { if (SelectedGroup == null || GroupMembers.Count == 0) return; var enabled = GroupMembers.Where(m => m.IsEnabled).ToList(); var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"{SelectedGroup.Name}.csv" }; if (dialog.ShowDialog() == true) { using var sw = new StreamWriter(dialog.FileName, false, Encoding.UTF8); sw.WriteLine("名称,类型,DN"); foreach (var m in enabled) sw.WriteLine($"{m.Name},{m.Type},{m.Dn}"); } }
    private async Task AddMemberAsync() { if (SelectedGroup == null || _currentSession == null || string.IsNullOrWhiteSpace(NewMemberKeyword) || Simulate) return; try { string? target = null; await _currentSession.ExecuteAsync(conn => { var resp = (SearchResponse)conn.SendRequest(new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(&(|(objectClass=user)(objectClass=computer))(|(sAMAccountName={NewMemberKeyword})(name={NewMemberKeyword})))", SearchScope.Subtree, "distinguishedName")); if (resp.Entries.Count > 0) target = resp.Entries[0].DistinguishedName; return true; }, default); if (target == null) return; await _currentSession.ExecuteAsync(conn => { var mod = new DirectoryAttributeModification { Name = "member", Operation = DirectoryAttributeOperation.Add }; mod.Add(target); conn.SendRequest(new ModifyRequest(SelectedGroup.Dn, mod)); return true; }, default); await LoadGroupMembersAsync(); } catch { } }
    private async Task BatchAddMemberAsync() { if (SelectedGroup == null || _currentSession == null || Simulate) return; var kws = BatchMemberKeywords.Split(new[] { '\r', '\n', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries); int success = 0; foreach (var kw in kws) { try { string? target = null; await _currentSession.ExecuteAsync(conn => { var resp = (SearchResponse)conn.SendRequest(new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(&(|(objectClass=user)(objectClass=computer))(|(sAMAccountName={kw.Trim()})(name={kw.Trim()})))", SearchScope.Subtree, "distinguishedName")); if (resp.Entries.Count > 0) target = resp.Entries[0].DistinguishedName; return true; }, default); if (target == null) continue; await _currentSession.ExecuteAsync(conn => { var mod = new DirectoryAttributeModification { Name = "member", Operation = DirectoryAttributeOperation.Add }; mod.Add(target); conn.SendRequest(new ModifyRequest(SelectedGroup.Dn, mod)); return true; }, default); success++; } catch { } } MessageBox.Show($"成功 {success}"); BatchMemberKeywords = ""; await LoadGroupMembersAsync(); }
    private async Task RemoveMemberAsync() { if (SelectedGroup == null || SelectedMember == null || _currentSession == null || Simulate) return; try { await _currentSession.ExecuteAsync(conn => { var mod = new DirectoryAttributeModification { Name = "member", Operation = DirectoryAttributeOperation.Delete }; mod.Add(SelectedMember.Dn); conn.SendRequest(new ModifyRequest(SelectedGroup.Dn, mod)); return true; }, default); await LoadGroupMembersAsync(); } catch { } }
    private async Task SyncDynamicGroupAsync() { if (SelectedGroup == null || _currentSession == null) { MessageBox.Show("请先选择目标组并连接域控。"); return; } if (string.IsNullOrWhiteSpace(DynamicGroupFilter) || Simulate) return; StatusText = "正在根据规则同步组成员..."; try { var targetDns = new List<string>(); await _currentSession.ExecuteAsync(conn => { var req = new SearchRequest(_currentSession.Profile.EffectiveBaseDn, DynamicGroupFilter, SearchScope.Subtree, "distinguishedName"); req.Controls.Add(new PageResultRequestControl(1000)); var resp = (SearchResponse)conn.SendRequest(req); foreach (SearchResultEntry entry in resp.Entries) targetDns.Add(entry.DistinguishedName); return true; }, default); if (targetDns.Count == 0) { StatusText = "未找到符合过滤条件的对象"; return; } int success = 0; foreach (var dn in targetDns) { try { await _currentSession.ExecuteAsync(conn => { var mod = new DirectoryAttributeModification { Name = "member", Operation = DirectoryAttributeOperation.Add }; mod.Add(dn); conn.SendRequest(new ModifyRequest(SelectedGroup.Dn, mod)); return true; }, default); success++; } catch { } } StatusText = $"动态组同步完成：成功添加 {success} 个成员到 {SelectedGroup.Name}"; AddLog("动态组同步", SelectedGroup.Name, $"依据过滤条件 '{DynamicGroupFilter}' 添加了 {success} 个成员"); await LoadGroupMembersAsync(); } catch (Exception ex) { StatusText = $"同步失败: {ex.Message}"; } }
}