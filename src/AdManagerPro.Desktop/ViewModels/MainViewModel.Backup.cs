using System;
using AdManagerPro.Core.Utils;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Linq;
using AdManagerPro.Core.Operations;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace AdManagerPro.Desktop.ViewModels;

public class BackupPreviewItem
{
    public string Dn { get; set; } = "";
    public string Name { get; set; } = "";
    public string ObjectClass { get; set; } = "";
    public string ActionStatus { get; set; } = ""; 
    public string DifferenceDetail { get; set; } = "";
    public int AttrCount { get; set; }
}

public class BackupFileRecord
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Timestamp { get; set; } = "";
}

public sealed partial class MainViewModel
{
    public ObservableCollection<BackupFileRecord> BackupFiles { get; } = new();
    public ObservableCollection<BackupPreviewItem> BackupPreviewList { get; } = new();

    public ICommand RefreshBackupsCommand { get; private set; } = null!;
    public ICommand ParseBackupCommand { get; private set; } = null!;
    public ICommand RestoreFromBackupCommand { get; private set; } = null!;
    public ICommand BackupOuCommand { get; private set; } = null!;
    public ICommand OpenBackupFolderCommand { get; private set; } = null!;

    private BackupFileRecord? _selectedBackupFile;
    public BackupFileRecord? SelectedBackupFile
    {
        get => _selectedBackupFile;
        set
        {
            _selectedBackupFile = value;
            OnPropertyChanged();
            BackupPreviewList.Clear();
            BackupSummary = "请点击[验证备份]解析文件并比对差异";
        }
    }

    private string _backupSummary = "";
    public string BackupSummary
    {
        get => _backupSummary;
        set
        {
            _backupSummary = value;
            OnPropertyChanged();
        }
    }

    private string _backupTargetOu = "OU=Sales,DC=iauto,DC=com";
    public string BackupTargetOu
    {
        get => _backupTargetOu;
        set
        {
            _backupTargetOu = value;
            OnPropertyChanged();
        }
    }

    private bool _overwriteExisting = true;
    public bool OverwriteExisting
    {
        get => _overwriteExisting;
        set
        {
            _overwriteExisting = value;
            OnPropertyChanged();
        }
    }

    private void InitBackupCommands()
    {
        RefreshBackupsCommand = new RelayCommand(_ => RefreshBackups());
        ParseBackupCommand = new RelayCommand(async _ => await ValidateBackupAsync());
        RestoreFromBackupCommand = new RelayCommand(async _ => await RestoreFromBackupAsync());
        BackupOuCommand = new RelayCommand(async _ => await BackupOuAsync(BackupTargetOu));
        OpenBackupFolderCommand = new RelayCommand(_ => OpenBackupFolder());
    }

    private void OpenBackupFolder()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Backups");
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start("explorer.exe", dir);
    }

    private void RefreshBackups()
    {
        BackupFiles.Clear();
        var backupDir = Path.Combine(AppContext.BaseDirectory, "Backups");
        if (!Directory.Exists(backupDir))
        {
            Directory.CreateDirectory(backupDir);
            return;
        }

        var files = Directory.GetFiles(backupDir, "*.json").OrderByDescending(f => f);
        foreach (var file in files)
        {
            var info = new FileInfo(file);
            BackupFiles.Add(new BackupFileRecord
            {
                FilePath = file,
                FileName = info.Name,
                Timestamp = info.CreationTime.ToString("yyyy-MM-dd HH:mm:ss")
            });
        }
        StatusText = $"已找到 {BackupFiles.Count} 个备份文件";
    }

    // =========================================================================
    // 辅助方法：忽略大小写从 JSON 字典中提取字符串值
    // =========================================================================
    private string GetJsonString(Dictionary<string, JsonElement> item, string key)
    {
        var kvp = item.FirstOrDefault(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (kvp.Key != null)
        {
            if (kvp.Value.ValueKind == JsonValueKind.Array)
            {
                return string.Join(" | ", kvp.Value.EnumerateArray().Select(e => e.GetString()).Where(s => s != null));
            }
            return kvp.Value.ToString();
        }
        return "";
    }

    private bool HasJsonKey(Dictionary<string, JsonElement> item, string key)
    {
        return item.Any(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    // =========================================================================
    // 阶段1：验证备份（终极排雷版：智能多级搜索，无视逗号转义，无视位置移动）
    // =========================================================================
    private async Task ValidateBackupAsync()
    {
        if (_currentSession == null) { MessageBox.Show("请先连接域控"); return; }
        if (SelectedBackupFile == null) { MessageBox.Show("请选择一个备份文件"); return; }

        StatusText = "正在解析备份文件...";
        BackupPreviewList.Clear();

        try
        {
            var json = await File.ReadAllTextAsync(SelectedBackupFile.FilePath);
            var data = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(json);
            if (data == null) return;

            int newCount = 0;
            int diffCount = 0;
            int sameCount = 0;
            int current = 0;
            int total = data.Count;
            var tempResults = new List<BackupPreviewItem>();

            var ignoreAttrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { 
                "objectguid", "objectsid", "whencreated", "whenchanged", "usncreated", "usnchanged", 
                "distinguishedname", "dscorepropagationdata", "instancetype", "replpropertymetadata", "memberof",
                "lastlogontimestamp", "lastlogon", "lastlogoff", "pwdlastset", "logoncount", "badpwdcount", "badpasswordtime", "msds-supportedencryptiontypes", "objectclass"
            };

            await ExecuteWithRetryAsync(async conn =>
            {
                tempResults.Clear();
                newCount = 0; diffCount = 0; sameCount = 0; current = 0;

                foreach (var item in data)
                {
                    current++;
                    if (current % 20 == 0 || current == total)
                    {
                        Application.Current.Dispatcher.Invoke(() => StatusText = $"正在比对：{current}/{total} 个对象...");
                    }

                    if (!HasJsonKey(item, "__dn")) continue;
                    var dn = GetJsonString(item, "__dn");
                    if (string.IsNullOrEmpty(dn)) continue;

                    var name = dn.Split(',')[0].Replace("CN=", "").Replace("OU=", "");
                    
                    // 智能类型推断
                    string objClass = "未知";
                    string ocStr = GetJsonString(item, "objectClass");
                    
                    if (ocStr.Contains("organizationalUnit", StringComparison.OrdinalIgnoreCase)) objClass = "OU";
                    else if (ocStr.Contains("computer", StringComparison.OrdinalIgnoreCase)) objClass = "计算机";
                    else if (ocStr.Contains("group", StringComparison.OrdinalIgnoreCase)) objClass = "组";
                    else if (ocStr.Contains("user", StringComparison.OrdinalIgnoreCase)) objClass = "用户";
                    
                    if (objClass == "未知")
                    {
                        if (HasJsonKey(item, "groupType")) objClass = "组";
                        else if (HasJsonKey(item, "userAccountControl")) objClass = HasJsonKey(item, "operatingSystem") ? "计算机" : "用户";
                        else if (dn.StartsWith("OU=", StringComparison.OrdinalIgnoreCase)) objClass = "OU";
                    }

                    // ================= 核心修复：多级安全搜索机制 =================
                    SearchResponse? resp = null;
                    string guidStr = GetJsonString(item, "objectGUID");
                    string samStr = GetJsonString(item, "sAMAccountName");
                    string cnStr = GetJsonString(item, "cn");

                    // 1. 优先用 objectGUID 查全域
                    if (!string.IsNullOrEmpty(guidStr))
                    {
                        try { resp = (SearchResponse)conn.SendRequest(new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(objectGUID={LdapFilter.Escape(guidStr)})", SearchScope.Subtree, "*")); } catch { }
                    }
                    
                    // 2. 其次用 sAMAccountName 查全域
                    if ((resp == null || resp.Entries.Count == 0) && !string.IsNullOrEmpty(samStr))
                    {
                        try { resp = (SearchResponse)conn.SendRequest(new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(sAMAccountName={LdapFilter.Escape(samStr)})", SearchScope.Subtree, "*")); } catch { }
                    }

                    // 3. 然后尝试用原 DN 精确查 Base（避开过滤器中的逗号转义问题）
                    if (resp == null || resp.Entries.Count == 0)
                    {
                        try { resp = (SearchResponse)conn.SendRequest(new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "*")); } catch { }
                    }
                    
                    // 4. 最后用 cn 查全域（兜底）
                    if ((resp == null || resp.Entries.Count == 0) && !string.IsNullOrEmpty(cnStr))
                    {
                        try { resp = (SearchResponse)conn.SendRequest(new SearchRequest(_currentSession.Profile.EffectiveBaseDn, $"(cn={LdapFilter.Escape(cnStr)})", SearchScope.Subtree, "*")); } catch { }
                    }

                    bool exists = resp != null && resp.Entries.Count > 0;
                    // ===============================================================

                    var diffDetail = "";
                    string actionStatus = "";

                    if (!exists)
                    {
                        actionStatus = "新增";
                        newCount++;
                    }
                    else
                    {
                        var adEntry = resp!.Entries[0];
                        var adDn = adEntry.DistinguishedName;
                        bool dnMoved = !adDn.Equals(dn, StringComparison.OrdinalIgnoreCase);
                        
                        var diffs = new List<string>();
                        if (dnMoved) diffs.Add("位置移动");

                        foreach (var kvp in item)
                        {
                            if (kvp.Key.StartsWith("__") || ignoreAttrs.Contains(kvp.Key)) continue;
                            
                            string backupVal = kvp.Value.ValueKind == JsonValueKind.Array 
                                ? string.Join(" | ", kvp.Value.EnumerateArray().Select(e => e.GetString()).Where(s => s != null)) 
                                : kvp.Value.ToString();

                            string adVal = "";
                            var adAttr = adEntry.Attributes[kvp.Key];
                            if (adAttr != null)
                            {
                                try { adVal = string.Join(" | ", adAttr.GetValues(typeof(string)).Cast<string>()); }
                                catch { adVal = BitConverter.ToString((byte[])adAttr.GetValues(typeof(byte[]))[0]!); }
                            }

                            if (backupVal != adVal) diffs.Add(kvp.Key);
                        }

                        if (diffs.Count > 0)
                        {
                            actionStatus = "有差异 (覆盖)";
                            diffDetail = string.Join(", ", diffs.Take(5)) + (diffs.Count > 5 ? "..." : "");
                            diffCount++;
                        }
                        else
                        {
                            actionStatus = "无差异 (跳过)";
                            sameCount++;
                        }
                    }

                    if (actionStatus != "无差异 (跳过)")
                    {
                        tempResults.Add(new BackupPreviewItem
                        {
                            Dn = dn,
                            Name = name,
                            ObjectClass = objClass,
                            ActionStatus = actionStatus,
                            DifferenceDetail = diffDetail,
                            AttrCount = item.Count - 1
                        });
                    }
                }
                return true;
            });

            foreach (var item in tempResults) BackupPreviewList.Add(item);
            BackupSummary = $"成功解析备份文件，共 {total} 个对象。待新增 {newCount} 个，有差异 {diffCount} 个，忽略无差异 {sameCount} 个。";
            StatusText = "备份文件验证比对完成。";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"验证失败: {ex.Message}");
            StatusText = "验证失败。";
        }
    }

    // =========================================================================
    // 阶段1：执行恢复
    // =========================================================================
    private async Task RestoreFromBackupAsync()
    {
        if (_currentSession == null || SelectedBackupFile == null || BackupPreviewList.Count == 0) return;

        if (Simulate)
        {
            AddLog("备份恢复", SelectedBackupFile.FileName, "演练模式拦截");
            MessageBox.Show("当前处于演练模式，恢复操作已拦截。", "演练拦截");
            return;
        }

        var confirm = MessageBox.Show(
            "即将根据验证结果将数据写回 AD，是否继续？\n\n已存在对象将执行: " + (OverwriteExisting ? "覆盖属性" : "跳过"),
            "确认恢复", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        StatusText = "正在执行恢复...";
        int success = 0, fail = 0;

        try
        {
            var json = await File.ReadAllTextAsync(SelectedBackupFile.FilePath);
            var data = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(json);
            if (data == null) return;

            _orchestrator.Simulate = Simulate;
            var previewMap = BackupPreviewList.ToDictionary(x => x.Dn, x => x, StringComparer.OrdinalIgnoreCase);

            foreach (var item in data)
            {
                if (!HasJsonKey(item, "__dn")) continue;
                var dn = GetJsonString(item, "__dn");
                if (string.IsNullOrEmpty(dn)) continue;

                if (!previewMap.TryGetValue(dn, out var preview)) continue;
                if (preview.ActionStatus == "无差异 (跳过)") continue;
                if (preview.ActionStatus.StartsWith("有差异") && !OverwriteExisting) continue;

                string action = preview.ActionStatus.StartsWith("新增") ? "Add" : "Modify";
                var backupJson = JsonSerializer.Serialize(item);

                var res = await _orchestrator.ExecuteAsync(
                    _currentSession.Profile,
                    new OperationRequest(
                        _currentSession.Profile.Id,
                        "RestoreBackupObject",
                        dn,
                        new()
                        {
                            ["BackupJson"] = backupJson,
                            ["Action"] = action
                        }),
                    default);

                if (res.Success && !res.Simulated) success++;
                else if (!res.Simulated)
                {
                    fail++;
                    AddUiLog("备份恢复", dn, $"失败: {res.Message}");
                }
            }

            MessageBox.Show($"恢复完成！成功处理 {success} 个对象，失败 {fail} 个。");
            StatusText = "恢复完成。";
            BackupPreviewList.Clear();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"恢复过程异常: {ex.Message}");
        }
    }

    // =========================================================================
    // 新建备份
    // =========================================================================
    public async Task BackupOuAsync(string targetOu)
    {
        if (_currentSession == null) return;
        try
        {
            var all = new List<Dictionary<string, string>>();
            StatusText = "正在扫描并备份指定 OU...";

            await _currentSession.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(targetOu, "(|(objectClass=user)(objectClass=computer)(objectClass=group)(objectClass=organizationalUnit))", SearchScope.Subtree, "*");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var obj = new Dictionary<string, string>();
                    foreach (string attr in entry.Attributes.AttributeNames)
                    {
                        try
                        {
                            if (attr.Equals("objectGUID", StringComparison.OrdinalIgnoreCase) || attr.Equals("objectSid", StringComparison.OrdinalIgnoreCase))
                            {
                                var bytes = entry.Attributes[attr].GetValues(typeof(byte[]));
                                if (bytes.Length > 0 && bytes[0] is byte[] b)
                                {
                                    obj[attr] = BitConverter.ToString(b).Replace("-", "");
                                }
                            }
                            else
                            {
                                var vals = entry.Attributes[attr].GetValues(typeof(string)).Cast<string>();
                                if (vals.Any()) obj[attr] = string.Join(" | ", vals);
                            }
                        }
                        catch { }
                    }
                    obj["__dn"] = entry.DistinguishedName;
                    all.Add(obj);
                }
                return true;
            }, default);

            var dir = Path.Combine(AppContext.BaseDirectory, "Backups");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"Backup_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));

            MessageBox.Show($"备份成功！\n\n文件已保存至:\n{file}", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
            StatusText = "备份成功。";
            RefreshBackups();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"备份失败: {ex.Message}");
        }
    }
}