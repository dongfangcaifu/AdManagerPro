using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Backup;

public sealed class GpoBackupRecord
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Domain { get; set; } = "";
    public string CreationTime { get; set; } = "";
    public string Comment { get; set; } = "";
    public string BackupDirectory { get; set; } = "";
}

public sealed class GpoBackupService
{
    private static string EscapePs(string? s)
        => (s ?? "").Replace("'", "''");

    /// <summary>
    /// 备份指定域的所有 GPO 到 backupDir。返回备份的 GPO 列表。
    /// 依赖本机安装的 GroupPolicy PowerShell 模块（GPMC）。
    /// </summary>
    public async Task<List<GpoBackupRecord>> BackupAllAsync(
        string domainDns, string backupDir, string? comment, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(backupDir))
            throw new InvalidOperationException("备份目录不能为空");

        Directory.CreateDirectory(backupDir);

        var script = $@"
$ErrorActionPreference = 'Stop'
try {{
    Import-Module GroupPolicy
    $params = @{{ All = $true; Path = '{EscapePs(backupDir)}' }}
    if ('{EscapePs(domainDns)}' -ne '') {{ $params.Domain = '{EscapePs(domainDns)}' }}
    if ('{EscapePs(comment)}' -ne '') {{ $params.Comment = '{EscapePs(comment)}' }}
    $r = @(Backup-GPO @params)
    $r | Select-Object @{{n='Id';e={{$_.Id.ToString()}}}}, @{{n='DisplayName';e={{$_.DisplayName}}}}, @{{n='Domain';e={{$_.GpoDomain}}}}, @{{n='CreationTime';e={{$_.CreationTime.ToString('yyyy-MM-dd HH:mm:ss')}}}}, @{{n='Comment';e={{$_.Comment}}}}, @{{n='BackupDirectory';e={{$_.BackupDirectory}}}} | ConvertTo-Json -Compress -Depth 4
    exit 0
}} catch {{
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}}
";
        var (exitCode, stdout, stderr) = await RunPowerShellAsync(script, ct).ConfigureAwait(false);
        if (exitCode != 0)
            throw new InvalidOperationException($"Backup-GPO 失败: {FirstNonEmpty(stderr, stdout)}");

        var trimmed = stdout.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return new List<GpoBackupRecord>();

        try
        {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var list = JsonSerializer.Deserialize<List<GpoBackupRecord>>(trimmed, options);
            return list ?? new List<GpoBackupRecord>();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"解析 Backup-GPO 输出失败: {ex.Message}; 原始输出: {TrimForMessage(trimmed)}");
        }
    }

    /// <summary>
    /// 从备份目录恢复 GPO。all=true 恢复全部；否则按 gpoName 或 gpoId（GPO 的 Guid）恢复。
    /// </summary>
    public async Task RestoreAsync(
        string backupDir, bool all, string? gpoName, string? gpoId, string? domainDns, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir))
            throw new InvalidOperationException("备份目录不存在");

        if (!all && string.IsNullOrWhiteSpace(gpoName) && string.IsNullOrWhiteSpace(gpoId))
            throw new InvalidOperationException("必须指定 All=true，或提供 GpoName / GpoId");

        if (!string.IsNullOrWhiteSpace(gpoId) && !Guid.TryParse(gpoId, out _))
            throw new InvalidOperationException("GpoId 必须是有效的 Guid");

        string selector;
        if (all)
            selector = "$params.All = $true";
        else if (!string.IsNullOrWhiteSpace(gpoName))
            selector = $"$params.Name = '{EscapePs(gpoName)}'";
        else
            selector = $"$params.Id = [Guid]'{EscapePs(gpoId)}'";

        var script = $@"
$ErrorActionPreference = 'Stop'
try {{
    Import-Module GroupPolicy
    $params = @{{ Path = '{EscapePs(backupDir)}' }}
    if ('{EscapePs(domainDns)}' -ne '') {{ $params.Domain = '{EscapePs(domainDns)}' }}
    {selector}
    Restore-GPO @params
    exit 0
}} catch {{
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}}
";
        var (exitCode, stdout, stderr) = await RunPowerShellAsync(script, ct).ConfigureAwait(false);
        if (exitCode != 0)
            throw new InvalidOperationException($"Restore-GPO 失败: {FirstNonEmpty(stderr, stdout)}");
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "(无输出)";
    }

    private static string TrimForMessage(string s)
        => s.Length <= 500 ? s : s.Substring(0, 500) + "...";

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(
        string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(encoded);

        using var proc = new Process { StartInfo = psi };

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromMinutes(15));

        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();

        try
        {
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "结束 GPO 备份进程失败 pid={Pid}", proc.Id);
            }
            throw;
        }

        var stdout = await outTask.ConfigureAwait(false);
        var stderr = await errTask.ConfigureAwait(false);
        return (proc.ExitCode, stdout, stderr);
    }
}