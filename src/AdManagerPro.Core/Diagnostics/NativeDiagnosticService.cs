using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.DirectoryServices.Protocols;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Diagnostics;

public class NativeDiagCheck
{
    public string Tool { get; set; } = "";
    public string Item { get; set; } = "";
    public string Dc { get; set; } = "";
    public string Status { get; set; } = "Pass"; // Pass / Warning / Fail
    public string Detail { get; set; } = "";
    public string Command { get; set; } = "";
}

public class NativeReplicationRecord
{
    public string SourceDc { get; set; } = "";
    public string DestinationDc { get; set; } = "";
    public string NamingContext { get; set; } = "";
    public int FailureCount { get; set; }
    public string LastSuccessTime { get; set; } = "";
    public string ErrorDetail { get; set; } = "";
}

public class NativeDiagSuggestion
{
    public string ProblemType { get; set; } = "";
    public string Description { get; set; } = "";
    public string Command { get; set; } = "";
    public string TargetDc { get; set; } = "";
    public bool CanExecuteRemotely { get; set; } = false;
}

public class NativeDiagResult
{
    public string Dc { get; set; } = "";
    public List<NativeDiagCheck> Checks { get; set; } = new();
    public List<NativeReplicationRecord> Replications { get; set; } = new();
    public List<NativeDiagSuggestion> Suggestions { get; set; } = new();
    public List<string> Commands { get; set; } = new();
    public string RawSummary { get; set; } = "";
}

public sealed class NativeDiagnosticService
{
    static NativeDiagnosticService()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "注册代码页编码提供程序失败");
        }
    }

    private static Encoding GetConsoleEncoding()
    {
        try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch { return Encoding.Default; }
    }

    private static bool IsCurrentSessionInTargetDomain(DomainProfile profile)
    {
        try
        {
            var current = IPGlobalProperties.GetIPGlobalProperties().DomainName ?? "";
            var target = profile.DomainDns?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(target)) return false;
            return string.Equals(current, target, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public Task<NativeDiagResult> RunAllAsync(DomainProfile profile, string? targetDc, CancellationToken ct)
        => RunAllAsync(profile, targetDc, null, null, ct);

    public async Task<NativeDiagResult> RunAllAsync(
        DomainProfile profile, string? targetDc, string? user, string? password, CancellationToken ct)
    {
        var dc = string.IsNullOrWhiteSpace(targetDc) ? profile.DomainDns?.Trim() ?? "" : targetDc.Trim();
        var result = await RunForDcAsync(profile, dc, user, password, ct);
        var fsmo = await RunFsmoAsync(profile, dc, user, password, ct);
        result.Checks.Add(fsmo);
        if (!string.IsNullOrWhiteSpace(fsmo.Command)) result.Commands.Add(fsmo.Command);
        result.Suggestions = BuildSuggestions(result);
        return result;
    }

    public async Task<NativeDiagResult> RunForDcAsync(
        DomainProfile profile, string dc, string? user, string? password, CancellationToken ct)
    {
        var result = new NativeDiagResult { Dc = dc };
        if (string.IsNullOrWhiteSpace(dc))
        {
            result.Checks.Add(new NativeDiagCheck { Tool = "dcdiag", Item = "DC", Dc = dc, Status = "Warning", Detail = "DC 主机名为空" });
            return result;
        }

        var reachable = await TestTcpAsync(dc, 389, 3000, ct);
        result.Checks.Add(new NativeDiagCheck
        {
            Tool = "reachability",
            Item = "DC 389 端口可达性",
            Dc = dc,
            Status = reachable ? "Pass" : "Warning",
            Detail = reachable ? "可达" : "DC 389 不可达，已跳过该 DC 的 dcdiag/repadmin/时间偏差检查"
        });
        if (!reachable)
            return result;

        var authUser = BuildAuthUser(profile, user);
        var inDomain = IsCurrentSessionInTargetDomain(profile);
        var forceExplicitCredentials = !inDomain;

        if (inDomain)
        {
            await RunDcdiagTestAsync(result, dc, "DNS 测试", "/test:DNS", authUser, password, false, ct);
            await RunDcdiagTestAsync(result, dc, "SYSVOL/NetLogon", "/test:netlogons", authUser, password, false, ct);
            await RunDcdiagTestAsync(result, dc, "Advertising", "/test:advertising", authUser, password, false, ct);
            await RunDcdiagTestAsync(result, dc, "Services", "/test:services", authUser, password, false, ct);
        }
        else
        {
            await RunDcdiagTestAsync(result, dc, "DNS 测试", "/test:DNS", authUser, password, true, ct);

            var skipDetail = "跳过（当前 Windows 会话未加入目标域，远程 dcdiag 测试不可用；请在域控或已加域管理机执行）";
            result.Checks.Add(new NativeDiagCheck { Tool = "dcdiag", Item = "SYSVOL/NetLogon", Dc = dc, Status = "Warning", Detail = skipDetail });
            result.Checks.Add(new NativeDiagCheck { Tool = "dcdiag", Item = "Advertising", Dc = dc, Status = "Warning", Detail = skipDetail });
            result.Checks.Add(new NativeDiagCheck { Tool = "dcdiag", Item = "Services", Dc = dc, Status = "Warning", Detail = skipDetail });
        }

        await RunRepadminShowReplAsync(result, dc, authUser, password, forceExplicitCredentials, ct);
        await RunTimeOffsetAsync(result, profile, dc, authUser, password, ct);

        result.Suggestions = BuildSuggestions(result);
        return result;
    }

    public Task<NativeDiagCheck> RunFsmoAsync(DomainProfile profile, string dc, CancellationToken ct)
        => RunFsmoAsync(profile, dc, null, null, ct);

    public async Task<NativeDiagCheck> RunFsmoAsync(
        DomainProfile profile, string dc, string? user, string? password, CancellationToken ct)
    {
        var domain = profile.DomainDns?.Trim() ?? "";
        var authUser = BuildAuthUser(profile, user);
        var forceExplicit = !IsCurrentSessionInTargetDomain(profile);

        var args = new List<string> { "query", "fsmo", $"/domain:{domain}" };
        var display = BuildDisplayCommand("netdom.exe", args);

        var (exit, stdout, stderr) = await RunProcessWithCredentialFallbackAsync(
            "netdom.exe", args, "/userD:", "/passwordD:", authUser, password, forceExplicit, 30, ct);

        var ok = exit == 0 && stdout.IndexOf("Schema master", StringComparison.OrdinalIgnoreCase) >= 0;

        string detail;
        if (ok)
        {
            detail = SummarizeFsmo(stdout);
        }
        else
        {
            detail = FirstNonEmpty(stderr, stdout, "netdom 执行失败或未安装工具");
        }

        return new NativeDiagCheck
        {
            Tool = "netdom",
            Item = "FSMO 角色",
            Dc = dc,
            Status = ok ? "Pass" : "Warning",
            Detail = detail,
            Command = display
        };
    }

    private static string SummarizeFsmo(string stdout)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var l = line.Trim();
            if (l.Length == 0) continue;

            if (l.IndexOf("Schema master", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("架构主机", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                map["架构"] = ExtractFsmoValue(l);
            }
            else if (l.IndexOf("Domain naming master", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     l.IndexOf("域命名主机", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                map["域命名"] = ExtractFsmoValue(l);
            }
            else if (l.IndexOf("PDC", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                map["PDC"] = ExtractFsmoValue(l);
            }
            else if (l.IndexOf("RID pool manager", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     l.IndexOf("RID 池管理器", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                map["RID"] = ExtractFsmoValue(l);
            }
            else if (l.IndexOf("Infrastructure master", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     l.IndexOf("结构主机", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                map["基础结构"] = ExtractFsmoValue(l);
            }
        }

        if (map.Count == 0)
        {
            return string.Join("; ", stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).Take(5));
        }

        return string.Join("; ", new[] { "架构", "域命名", "PDC", "RID", "基础结构" }
            .Where(k => map.ContainsKey(k))
            .Select(k => $"{k}={map[k]}"));
    }

    private static string ExtractFsmoValue(string line)
    {
        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1) return "";
        return parts.Last().Trim();
    }

    private async Task RunDcdiagTestAsync(
        NativeDiagResult result, string dc, string item, string testArg,
        string? authUser, string? password, bool forceExplicit, CancellationToken ct)
    {
        var args = new List<string> { $"/s:{dc}", testArg };
        var display = BuildDisplayCommand("dcdiag.exe", args);
        result.Commands.Add(display);

        var (exit, stdout, stderr) = await RunProcessWithCredentialFallbackAsync(
            "dcdiag.exe", args, "/u:", "/p:", authUser, password, forceExplicit, 120, ct);

        result.Checks.Add(AnalyzeDcdiag("dcdiag", item, dc, exit, stdout, stderr, display));
    }

    private static NativeDiagCheck AnalyzeDcdiag(
        string tool, string item, string dc, int exit, string stdout, string stderr, string cmd)
    {
        if (exit != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            return new NativeDiagCheck
            {
                Tool = tool,
                Item = item,
                Dc = dc,
                Status = "Warning",
                Detail = FirstNonEmpty(stderr, "dcdiag 执行失败或未安装 RSAT/AD DS 工具"),
                Command = cmd
            };
        }

        var text = stdout + "\n" + stderr;

        if (text.IndexOf("1326", StringComparison.Ordinal) >= 0 ||
            text.IndexOf("拒绝访问", StringComparison.OrdinalIgnoreCase) >= 0 ||
            text.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return new NativeDiagCheck
            {
                Tool = tool,
                Item = item,
                Dc = dc,
                Status = "Warning",
                Detail = "当前会话无权限执行 dcdiag，且显式凭据未成功；请确认程序使用的域账号为域管理员",
                Command = cmd
            };
        }

        if (text.IndexOf("错误为 67", StringComparison.OrdinalIgnoreCase) >= 0 ||
            text.IndexOf("找不到网络名", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return new NativeDiagCheck
            {
                Tool = tool,
                Item = item,
                Dc = dc,
                Status = "Warning",
                Detail = "SMB 445/网络名解析受限（错误 67），已跳过该项；请在域控或已加域管理机执行",
                Command = cmd
            };
        }

        var failedLines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(l =>
                (l.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 l.IndexOf("失败", StringComparison.OrdinalIgnoreCase) >= 0) &&
                l.IndexOf("passed", StringComparison.OrdinalIgnoreCase) < 0)
            .Select(l => l.Trim())
            .Take(8)
            .ToList();

        return new NativeDiagCheck
        {
            Tool = tool,
            Item = item,
            Dc = dc,
            Status = failedLines.Count == 0 ? "Pass" : "Fail",
            Detail = failedLines.Count == 0 ? "通过" : string.Join(" | ", failedLines),
            Command = cmd
        };
    }

    private async Task RunRepadminShowReplAsync(
        NativeDiagResult result, string dc, string? authUser, string? password,
        bool forceExplicit, CancellationToken ct)
    {
        var args = new List<string> { "/showrepl", dc, $"/homeserver:{dc}", "/csv" };
        var display = BuildDisplayCommand("repadmin.exe", args);
        result.Commands.Add(display);

        var (exit, stdout, stderr) = await RunProcessWithCredentialFallbackAsync(
            "repadmin.exe", args, "/u:", "/pw:", authUser, password, forceExplicit, 120, ct);

        if (exit != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            var err = FirstNonEmpty(stderr, "repadmin /showrepl 执行失败或未安装工具");
            result.Checks.Add(new NativeDiagCheck
            {
                Tool = "repadmin",
                Item = "showrepl",
                Dc = dc,
                Status = "Warning",
                Detail = err,
                Command = display
            });
            result.Replications.Add(new NativeReplicationRecord
            {
                SourceDc = dc,
                DestinationDc = dc,
                NamingContext = "showrepl",
                FailureCount = 1,
                LastSuccessTime = "",
                ErrorDetail = err
            });
            return;
        }

        if (stdout.IndexOf("No inbound neighbors", StringComparison.OrdinalIgnoreCase) >= 0 ||
            stdout.IndexOf("没有入站邻居", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            result.Replications.Add(new NativeReplicationRecord
            {
                SourceDc = dc,
                DestinationDc = dc,
                NamingContext = "全部",
                FailureCount = 0,
                LastSuccessTime = "",
                ErrorDetail = "无入站复制伙伴"
            });
            result.Checks.Add(new NativeDiagCheck
            {
                Tool = "repadmin",
                Item = "showrepl",
                Dc = dc,
                Status = "Pass",
                Detail = "无入站复制伙伴",
                Command = display
            });
            return;
        }

        var records = ParseShowReplCsv(stdout, dc);
        if (records.Count == 0) records = ParseShowReplText(stdout, dc);

        if (records.Count == 0)
        {
            var errLine = ExtractRepadminError(stdout) ?? FirstLine(stdout);
            if (string.IsNullOrWhiteSpace(errLine)) errLine = "未解析到复制记录";

            if (errLine.IndexOf("主服务器", StringComparison.OrdinalIgnoreCase) >= 0 ||
                errLine.IndexOf("primary server", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                errLine = $"repadmin 无法连接目标 DC（{dc}），可能是 DC 不可达或 RPC 被阻断";
            }

            result.Checks.Add(new NativeDiagCheck
            {
                Tool = "repadmin",
                Item = "showrepl",
                Dc = dc,
                Status = "Warning",
                Detail = errLine,
                Command = display
            });
            result.Replications.Add(new NativeReplicationRecord
            {
                SourceDc = dc,
                DestinationDc = dc,
                NamingContext = "showrepl",
                FailureCount = 1,
                LastSuccessTime = "",
                ErrorDetail = errLine
            });
            return;
        }

        result.Replications.AddRange(records);

        var failed = records.Where(r => r.FailureCount > 0).ToList();
        result.Checks.Add(new NativeDiagCheck
        {
            Tool = "repadmin",
            Item = "showrepl",
            Dc = dc,
            Status = failed.Count == 0 ? "Pass" : "Fail",
            Detail = failed.Count == 0
                ? $"复制记录 {records.Count} 条，无失败"
                : $"失败 {failed.Count} 条: " + string.Join(" | ", failed.Take(5).Select(r =>
                    $"{r.SourceDc}->{r.DestinationDc} [{r.NamingContext}] {r.FailureCount}")),
            Command = display
        });
    }

    private static List<NativeReplicationRecord> ParseShowReplCsv(string stdout, string checkedDc)
    {
        var records = new List<NativeReplicationRecord>();
        var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (lines.Count == 0) return records;

        int headerIndex = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.IndexOf("Source DSA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("Naming Context", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("源 DSA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("命名上下文", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("Destination DSA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("目标 DSA", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                headerIndex = i;
                break;
            }
        }

        if (headerIndex < 0) return records;

        var headerCols = SplitCsvLine(lines[headerIndex]);
        int idxSource = -1, idxDest = -1, idxNc = -1, idxFails = -1, idxLastSuccess = -1, idxLastFail = -1, idxStatus = -1, idxMessage = -1;

        for (int i = 0; i < headerCols.Length; i++)
        {
            var c = headerCols[i];
            if (ContainsAny(c, "Source DSA", "源 DSA", "源DSA")) idxSource = i;
            else if (ContainsAny(c, "Destination DSA", "目标 DSA", "目标DSA", "Destination")) idxDest = i;
            else if (ContainsAny(c, "Naming Context", "命名上下文")) idxNc = i;
            else if (ContainsAny(c, "consecutive failures", "失败次数", "连续失败")) idxFails = i;
            else if (ContainsAny(c, "Last Success", "上次成功")) idxLastSuccess = i;
            else if (ContainsAny(c, "Last Failure", "上次失败")) idxLastFail = i;
            else if (ContainsAny(c, "Status", "状态")) idxStatus = i;
            else if (ContainsAny(c, "Message", "消息")) idxMessage = i;
        }

        if (idxSource < 0 && idxNc < 0) return records;

        for (int i = headerIndex + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.StartsWith("***") || line.StartsWith("---") || line.StartsWith("===")) continue;

            var parts = SplitCsvLine(line);
            if (parts.Length == 0) continue;

            string Get(int idx) => idx >= 0 && idx < parts.Length ? parts[idx].Trim() : "";

            var source = Get(idxSource);
            var dest = Get(idxDest);
            var nc = Get(idxNc);
            var failsStr = Get(idxFails);
            var lastSuccess = Get(idxLastSuccess);
            var lastFail = Get(idxLastFail);
            var status = Get(idxStatus);
            var message = Get(idxMessage);

            if (string.IsNullOrWhiteSpace(source) && string.IsNullOrWhiteSpace(nc)) continue;

            if (string.IsNullOrWhiteSpace(dest)) dest = checkedDc;
            if (string.IsNullOrWhiteSpace(source)) source = checkedDc;

            if (!int.TryParse(failsStr, out var fails))
            {
                fails = (status + " " + message).IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (status + " " + message).IndexOf("失败", StringComparison.OrdinalIgnoreCase) >= 0
                    ? 1 : 0;
            }

            records.Add(new NativeReplicationRecord
            {
                SourceDc = source,
                DestinationDc = dest,
                NamingContext = string.IsNullOrWhiteSpace(nc) ? "全部" : nc,
                FailureCount = fails,
                LastSuccessTime = lastSuccess,
                ErrorDetail = fails > 0 ? FirstNonEmpty(message, status, lastFail, "复制失败") : "正常"
            });
        }

        return records;
    }

    private static List<NativeReplicationRecord> ParseShowReplText(string stdout, string checkedDc)
    {
        var records = new List<NativeReplicationRecord>();
        var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        string? currentSource = null;
        string currentNc = "";
        int currentFails = 0;
        string currentLastSuccess = "";
        string currentError = "";
        bool hasData = false;

        void Flush()
        {
            if (!hasData) return;
            var src = string.IsNullOrWhiteSpace(currentSource) ? checkedDc : currentSource!;
            records.Add(new NativeReplicationRecord
            {
                SourceDc = src,
                DestinationDc = checkedDc,
                NamingContext = string.IsNullOrWhiteSpace(currentNc) ? "全部" : currentNc,
                FailureCount = currentFails,
                LastSuccessTime = currentLastSuccess,
                ErrorDetail = currentFails > 0 ? FirstNonEmpty(currentError, "复制失败") : "正常"
            });
            hasData = false;
            currentNc = "";
            currentFails = 0;
            currentLastSuccess = "";
            currentError = "";
        }

        foreach (var line in lines)
        {
            if (line.StartsWith("Source:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("源:", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                currentSource = line.Substring(line.IndexOf(':') + 1).Trim();
                hasData = true;
                continue;
            }

            if (line.StartsWith("Naming Context:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("命名上下文:", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                currentNc = line.Substring(line.IndexOf(':') + 1).Trim();
                hasData = true;
                continue;
            }

            var failsMatch = Regex.Match(line, @"consecutive failures\s*:\s*(\d+)|连续失败次数\s*[:：]\s*(\d+)|(\d+)\s+consecutive failures", RegexOptions.IgnoreCase);
            if (failsMatch.Success)
            {
                var val = failsMatch.Groups[1].Success ? failsMatch.Groups[1].Value :
                          failsMatch.Groups[2].Success ? failsMatch.Groups[2].Value : failsMatch.Groups[3].Value;
                if (int.TryParse(val, out var f))
                {
                    currentFails = f;
                    hasData = true;
                }
                continue;
            }

            if (line.StartsWith("Last success", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("上次成功", StringComparison.OrdinalIgnoreCase))
            {
                currentLastSuccess = line.Substring(line.IndexOf(':') + 1).Trim();
                hasData = true;
                continue;
            }

            if (line.StartsWith("Last failure", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Last error", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("上次失败", StringComparison.OrdinalIgnoreCase))
            {
                currentError = line.Substring(line.IndexOf(':') + 1).Trim();
                hasData = true;
                continue;
            }
        }

        Flush();
        return records;
    }

    private static string[] SplitCsvLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return Array.Empty<string>();
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else inQuotes = !inQuotes;
            }
            else if (ch == ',' && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else sb.Append(ch);
        }
        result.Add(sb.ToString());
        return result.ToArray();
    }

    private static string? ExtractRepadminError(string stdout)
    {
        foreach (var line in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var l = line.Trim();
            if (l.Length == 0) continue;
            if (l.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("DsBind", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("0x", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("失败", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("无法", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("拒绝", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return l;
            }
        }
        return null;
    }

    private static bool ContainsAny(string text, params string[] values)
        => values.Any(v => text.IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0);

    private async Task RunTimeOffsetAsync(
        NativeDiagResult result, DomainProfile profile, string dc,
        string? authUser, string? password, CancellationToken ct)
    {
        var display = $"LDAP RootDSE currentTime ({dc})";
        result.Commands.Add(display);

        var ldapOffset = await TryGetLdapTimeOffsetAsync(profile, dc, authUser, password);
        if (ldapOffset.HasValue)
        {
            var abs = Math.Abs(ldapOffset.Value);
            var isOver = abs > 300;
            result.Checks.Add(new NativeDiagCheck
            {
                Tool = "ldap-time",
                Item = "时间偏差",
                Dc = dc,
                Status = isOver ? "Warning" : "Pass",
                Detail = isOver ? $"超过 5 分钟（偏差 {abs:F0} 秒）" : $"偏差 {abs:F2} 秒",
                Command = display
            });
            return;
        }

        // 回退 w32tm（未加域会话下可能失败）
        var args = new List<string> { "/stripchart", $"/computer:{dc}", "/samples:1", "/dataonly" };
        var w32Display = BuildDisplayCommand("w32tm.exe", args);
        result.Commands.Add(w32Display);

        var (exit, stdout, stderr) = await RunProcessAsync("w32tm.exe", args, 10, ct);

        if (exit != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            result.Checks.Add(new NativeDiagCheck
            {
                Tool = "w32tm",
                Item = "时间偏差",
                Dc = dc,
                Status = "Warning",
                Detail = FirstNonEmpty(stderr, "w32tm 执行失败"),
                Command = w32Display
            });
            return;
        }

        var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        var dataLine = lines.LastOrDefault(l => l.Contains(','));
        if (dataLine == null)
        {
            result.Checks.Add(new NativeDiagCheck
            {
                Tool = "w32tm",
                Item = "时间偏差",
                Dc = dc,
                Status = "Warning",
                Detail = "未能解析 w32tm 输出",
                Command = w32Display
            });
            return;
        }

        var errMatch = Regex.Match(dataLine, @"0x[0-9A-Fa-f]+");
        var parts = dataLine.Split(',');
        var dataPart = parts.Length > 1 ? parts[1].Trim() : "";
        var tail = parts.Length > 2 ? string.Join(",", parts.Skip(2)) : "";

        var isError = errMatch.Success
                      || dataPart.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                      || dataPart.IndexOf("失败", StringComparison.OrdinalIgnoreCase) >= 0
                      || dataPart.IndexOf("无法", StringComparison.OrdinalIgnoreCase) >= 0
                      || tail.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                      || tail.IndexOf("0x", StringComparison.OrdinalIgnoreCase) >= 0;

        if (isError)
        {
            var detail = errMatch.Success
                ? $"时间偏差获取失败（{errMatch.Value}）"
                : $"时间偏差获取失败: {dataPart}";
            result.Checks.Add(new NativeDiagCheck
            {
                Tool = "w32tm",
                Item = "时间偏差",
                Dc = dc,
                Status = "Warning",
                Detail = detail,
                Command = w32Display
            });
            return;
        }

        var offsetStr = dataPart.TrimEnd('s').Trim();
        if (offsetStr.StartsWith("+")) offsetStr = offsetStr.Substring(1);

        double offset;
        if (!double.TryParse(offsetStr, NumberStyles.Float, CultureInfo.InvariantCulture, out offset))
        {
            var numberMatch = Regex.Match(dataLine, @"([+-]?\d+(?:\.\d+)?)s?");
            if (numberMatch.Success &&
                double.TryParse(numberMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out offset))
            {
                // parsed
            }
            else
            {
                result.Checks.Add(new NativeDiagCheck
                {
                    Tool = "w32tm",
                    Item = "时间偏差",
                    Dc = dc,
                    Status = "Warning",
                    Detail = $"无法解析偏差: {dataLine}",
                    Command = w32Display
                });
                return;
            }
        }

        var absVal = Math.Abs(offset);
        var over = absVal > 300;
        result.Checks.Add(new NativeDiagCheck
        {
            Tool = "w32tm",
            Item = "时间偏差",
            Dc = dc,
            Status = over ? "Warning" : "Pass",
            Detail = over ? $"超过 5 分钟（偏差 {absVal:F0} 秒）" : $"偏差 {absVal:F2} 秒",
            Command = w32Display
        });
    }

    private static async Task<double?> TryGetLdapTimeOffsetAsync(
        DomainProfile profile, string dc, string? authUser, string? password)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(authUser) || string.IsNullOrWhiteSpace(password))
                return null;

            var port = profile.UseLdaps ? 636 : 389;
            using var conn = new LdapConnection(new LdapDirectoryIdentifier(dc, port, true, false));
            conn.SessionOptions.SecureSocketLayer = profile.UseLdaps;
            conn.SessionOptions.ProtocolVersion = 3;
            conn.AuthType = AuthType.Basic;
            conn.Credential = new NetworkCredential(authUser, password);
            if (profile.UseLdaps && profile.AllowUntrustedCert)
                conn.SessionOptions.VerifyServerCertificate = (_, _) => true;

            conn.Timeout = TimeSpan.FromSeconds(8);
            conn.Bind();

            var req = new SearchRequest("", "(objectClass=*)", SearchScope.Base, "currentTime");
            var resp = (SearchResponse)conn.SendRequest(req);
            if (resp.Entries.Count == 0) return null;

            var val = resp.Entries[0].Attributes["currentTime"]?[0]?.ToString();
            if (string.IsNullOrWhiteSpace(val)) return null;

            if (DateTime.TryParseExact(
                    val,
                    "yyyyMMddHHmmss.0Z",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out var dt))
            {
                return (dt - DateTime.UtcNow).TotalSeconds;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static List<NativeDiagSuggestion> BuildSuggestions(NativeDiagResult result)
    {
        var suggestions = new List<NativeDiagSuggestion>();

        foreach (var c in result.Checks.Where(x => x.Status == "Fail"))
        {
            suggestions.Add(new NativeDiagSuggestion
            {
                ProblemType = c.Tool,
                Description = $"{c.Item}: {c.Detail}",
                Command = SuggestCommandForCheck(c),
                TargetDc = c.Dc,
                CanExecuteRemotely = false
            });
        }

        foreach (var r in result.Replications.Where(x => x.FailureCount > 0))
        {
            var target = string.IsNullOrWhiteSpace(r.DestinationDc) ? r.SourceDc : r.DestinationDc;
            suggestions.Add(new NativeDiagSuggestion
            {
                ProblemType = "复制异常",
                Description = $"{r.SourceDc} -> {r.DestinationDc} [{r.NamingContext}] 失败 {r.FailureCount}: {r.ErrorDetail}",
                Command = $"repadmin /showrepl {target} /homeserver:{target} /csv",
                TargetDc = target,
                CanExecuteRemotely = false
            });
        }

        return suggestions;
    }

    private static string SuggestCommandForCheck(NativeDiagCheck c)
    {
        if (c.Tool == "dcdiag")
        {
            var test = c.Item switch
            {
                "DNS 测试" => "/test:DNS",
                "SYSVOL/NetLogon" => "/test:netlogons",
                "Advertising" => "/test:advertising",
                "Services" => "/test:services",
                _ => "/test:DNS"
            };
            return $"dcdiag /s:{c.Dc} {test} /v";
        }
        if (c.Tool == "repadmin") return $"repadmin /showrepl {c.Dc} /homeserver:{c.Dc} /csv";
        if (c.Tool == "w32tm") return "w32tm /resync";
        if (c.Tool == "netdom") return "netdom query fsmo";
        if (c.Tool == "reachability") return $"Test-NetConnection -ComputerName {c.Dc} -Port 389";
        return "";
    }

    private static string? BuildAuthUser(DomainProfile profile, string? user)
    {
        if (string.IsNullOrWhiteSpace(user)) return null;
        var u = user.Trim();
        if (u.Contains('\\') || u.Contains('@')) return u;

        var domain = profile.DomainDns?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(domain)) return u;

        var shortDomain = domain.Split('.')[0].ToUpperInvariant();
        return $"{shortDomain}\\{u}";
    }

    private static void AppendCredentials(
        List<string> args, string userPrefix, string pwdPrefix, string? authUser, string? password)
    {
        if (string.IsNullOrWhiteSpace(authUser) || string.IsNullOrWhiteSpace(password)) return;
        args.Add(userPrefix + authUser);
        args.Add(pwdPrefix + password);
    }

    private static string BuildDisplayCommand(string fileName, List<string> args)
    {
        var joined = string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        return SanitizeCommand($"{fileName} {joined}");
    }

    private static string SanitizeCommand(string cmd)
    {
        if (string.IsNullOrEmpty(cmd)) return cmd;
        cmd = Regex.Replace(cmd, @"(/p:|/pw:|/passwordD:)(\S+)", "$1***", RegexOptions.IgnoreCase);
        cmd = Regex.Replace(cmd, @"(/p:|/pw:|/passwordD:)""([^""]*)""", "$1\"***\"", RegexOptions.IgnoreCase);
        return cmd;
    }

    private static bool LooksLikeAuthFailure(int exit, string stdout, string stderr)
    {
        if (exit == 0) return false;
        var text = stdout + "\n" + stderr;
        return text.IndexOf("1326", StringComparison.Ordinal) >= 0
            || text.IndexOf("拒绝访问", StringComparison.OrdinalIgnoreCase) >= 0
            || text.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0
            || text.IndexOf("Logon failure", StringComparison.OrdinalIgnoreCase) >= 0
            || text.IndexOf("登录失败", StringComparison.OrdinalIgnoreCase) >= 0
            || text.IndexOf("The supplied credential is invalid", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessWithCredentialFallbackAsync(
        string fileName, List<string> baseArgs, string userPrefix, string pwdPrefix,
        string? authUser, string? password, bool forceExplicit, int timeoutSeconds, CancellationToken ct)
    {
        if (forceExplicit)
        {
            if (!string.IsNullOrWhiteSpace(authUser) && !string.IsNullOrWhiteSpace(password))
            {
                var explicitArgs = new List<string>(baseArgs);
                AppendCredentials(explicitArgs, userPrefix, pwdPrefix, authUser, password);
                return await RunProcessAsync(fileName, explicitArgs, timeoutSeconds, ct);
            }
            return await RunProcessAsync(fileName, baseArgs, timeoutSeconds, ct);
        }

        var first = await RunProcessAsync(fileName, baseArgs, timeoutSeconds, ct);
        if (!LooksLikeAuthFailure(first.ExitCode, first.StdOut, first.StdErr))
            return first;

        if (string.IsNullOrWhiteSpace(authUser) || string.IsNullOrWhiteSpace(password))
            return first;

        var retryArgs = new List<string>(baseArgs);
        AppendCredentials(retryArgs, userPrefix, pwdPrefix, authUser, password);
        return await RunProcessAsync(fileName, retryArgs, timeoutSeconds, ct);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName, List<string> args, int timeoutSeconds, CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            var encoding = GetConsoleEncoding();
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = encoding,
                StandardErrorEncoding = encoding
            };

            foreach (var a in args) psi.ArgumentList.Add(a);

            proc = new Process { StartInfo = psi };
            proc.Start();

            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            await proc.WaitForExitAsync(timeoutCts.Token);
            var stdout = await outTask;
            var stderr = await errTask;
            return (proc.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch (Exception killEx)
            {
                Serilog.Log.Warning(killEx, "结束诊断子进程失败");
            }
            return (-1, "", "命令执行超时");
        }
        catch (Exception ex)
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch (Exception killEx)
            {
                Serilog.Log.Warning(killEx, "结束诊断子进程失败");
            }
            return (-1, "", ex.Message);
        }
        finally { proc?.Dispose(); }
    }

    private static async Task<bool> TestTcpAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(host, port);
            var completed = await Task.WhenAny(task, Task.Delay(timeoutMs, ct));
            return completed == task && client.Connected;
        }
        catch { return false; }
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim() ?? "";
    }
}