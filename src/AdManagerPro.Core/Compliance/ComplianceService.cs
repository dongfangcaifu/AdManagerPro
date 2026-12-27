using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Compliance;

public class ComplianceCheckItem
{
    public string Category { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = ""; // Pass / Fail / Warning
    public string Detail { get; set; } = "";
    public List<string> AffectedAccounts { get; set; } = new();

    public string AffectedAccountsText =>
        AffectedAccounts == null || AffectedAccounts.Count == 0
            ? ""
            : string.Join(", ", AffectedAccounts);
}

public class ComplianceService
{
    private readonly DomainSessionManager _sessions;
    public ComplianceService(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<List<ComplianceCheckItem>> RunAllChecksAsync(DomainProfile profile, CancellationToken ct)
    {
        var results = new List<ComplianceCheckItem>();
        var session = _sessions.GetOrCreate(profile);

        // 1. 密码策略检查
        try
        {
            await session.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(profile.EffectiveBaseDn, "(objectClass=domainDNS)", SearchScope.Base,
                    "minPwdLength", "pwdProperties", "pwdHistoryLength", "maxPwdAge");
                var resp = (SearchResponse)conn.SendRequest(req);
                if (resp.Entries.Count == 0) return false;

                var entry = resp.Entries[0];
                var minLen = int.TryParse(entry.Attributes["minPwdLength"]?[0]?.ToString(), out var l) ? l : 0;
                var pwdProps = int.TryParse(entry.Attributes["pwdProperties"]?[0]?.ToString(), out var p) ? p : 0;
                var history = int.TryParse(entry.Attributes["pwdHistoryLength"]?[0]?.ToString(), out var h) ? h : 0;
                var maxAgeRaw = long.TryParse(entry.Attributes["maxPwdAge"]?[0]?.ToString(), out var a) ? a : 0;

                var complexityEnabled = (pwdProps & 1) == 1;
                var maxAgeDays = maxAgeRaw == 0 ? 0 : (int)Math.Abs(maxAgeRaw / 864000000000);

                results.Add(new ComplianceCheckItem { Category = "密码策略", Name = "密码最小长度 >= 8", Status = minLen >= 8 ? "Pass" : "Fail", Detail = $"当前: {minLen}" });
                results.Add(new ComplianceCheckItem { Category = "密码策略", Name = "启用密码复杂性", Status = complexityEnabled ? "Pass" : "Fail", Detail = complexityEnabled ? "已启用" : "未启用" });
                results.Add(new ComplianceCheckItem { Category = "密码策略", Name = "密码历史 >= 24", Status = history >= 24 ? "Pass" : "Warning", Detail = $"当前: {history}" });
                results.Add(new ComplianceCheckItem { Category = "密码策略", Name = "密码最长使用期限 <= 90 天", Status = maxAgeDays <= 90 && maxAgeDays > 0 ? "Pass" : "Warning", Detail = maxAgeDays == 0 ? "永不过期" : $"{maxAgeDays} 天" });
                return true;
            }, ct);
        }
        catch (Exception ex)
        {
            results.Add(new ComplianceCheckItem { Category = "密码策略", Name = "查询失败", Status = "Fail", Detail = ex.Message });
        }

        // 2. 特权组检查（排除已禁用账户）
        var privilegedGroups = new[] { "Domain Admins", "Enterprise Admins", "Schema Admins" };
        foreach (var group in privilegedGroups)
        {
            try
            {
                await session.ExecuteAsync(conn =>
                {
                    var req = new SearchRequest(profile.EffectiveBaseDn, $"(&(objectClass=group)(cn={group}))", SearchScope.Subtree, "member");
                    var resp = (SearchResponse)conn.SendRequest(req);

                    var enabledMembers = new List<string>();
                    if (resp.Entries.Count > 0 && resp.Entries[0].Attributes["member"] != null)
                    {
                        var dns = resp.Entries[0].Attributes["member"].GetValues(typeof(string)).Cast<string>();
                        foreach (var dn in dns)
                        {
                            var info = GetMemberInfo(conn, dn);
                            if (info.IsDisabled) continue;
                            if (!string.IsNullOrEmpty(info.Name)) enabledMembers.Add(info.Name);
                        }
                    }

                    results.Add(new ComplianceCheckItem
                    {
                        Category = "特权账户",
                        Name = $"{group} 成员数量（已启用）",
                        Status = enabledMembers.Count <= 3 ? "Pass" : "Warning",
                        Detail = $"{enabledMembers.Count} 人（已排除禁用账户）",
                        AffectedAccounts = enabledMembers
                    });
                    return true;
                }, ct);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "检查特权账户组成员失败");
            }
        }

        // 3. 闲置账户 (90 天未登录，仅启用账户)
        try
        {
            var accounts = new List<string>();
            await session.ExecuteAsync(conn =>
            {
                var cutoff = DateTime.UtcNow.AddDays(-90).ToFileTime();
                var filter = $"(&(objectClass=user)(objectCategory=person)(!(userAccountControl:1.2.840.113556.1.4.803:=2))(lastLogonTimestamp<={cutoff}))";
                var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree, "sAMAccountName", "userAccountControl");
                req.Controls.Add(new PageResultRequestControl(1000));

                while (true)
                {
                    var resp = (SearchResponse)conn.SendRequest(req);
                    foreach (SearchResultEntry entry in resp.Entries)
                    {
                        var sam = entry.Attributes["sAMAccountName"]?[0]?.ToString();
                        if (string.IsNullOrEmpty(sam)) continue;
                        if (IsDisabledUac(entry.Attributes["userAccountControl"]?[0]?.ToString())) continue;
                        accounts.Add(sam);
                    }

                    var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                    if (page == null || page.Cookie.Length == 0) break;
                    req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                }
                return true;
            }, ct);

            results.Add(new ComplianceCheckItem
            {
                Category = "账户卫生",
                Name = "超过 90 天未登录的已启用账户",
                Status = accounts.Count == 0 ? "Pass" : "Warning",
                Detail = $"{accounts.Count} 个（已排除禁用账户）",
                AffectedAccounts = accounts
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "检查长期未登录账户失败");
        }

        // 4. 密码永不过期账户（仅启用账户）
        try
        {
            var accounts = new List<string>();
            await session.ExecuteAsync(conn =>
            {
                var filter = "(&(objectClass=user)(objectCategory=person)(userAccountControl:1.2.840.113556.1.4.803:=65536)(!(userAccountControl:1.2.840.113556.1.4.803:=2)))";
                var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree, "sAMAccountName", "userAccountControl");
                req.Controls.Add(new PageResultRequestControl(1000));

                while (true)
                {
                    var resp = (SearchResponse)conn.SendRequest(req);
                    foreach (SearchResultEntry entry in resp.Entries)
                    {
                        var sam = entry.Attributes["sAMAccountName"]?[0]?.ToString();
                        if (string.IsNullOrEmpty(sam)) continue;
                        if (IsDisabledUac(entry.Attributes["userAccountControl"]?[0]?.ToString())) continue;
                        accounts.Add(sam);
                    }

                    var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                    if (page == null || page.Cookie.Length == 0) break;
                    req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
                }
                return true;
            }, ct);

            results.Add(new ComplianceCheckItem
            {
                Category = "账户卫生",
                Name = "密码永不过期的已启用账户",
                Status = accounts.Count == 0 ? "Pass" : "Fail",
                Detail = $"{accounts.Count} 个（已排除禁用账户）",
                AffectedAccounts = accounts
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "检查密码永不过期账户失败");
        }

        return results;
    }

    private static bool IsDisabledUac(string? uacStr)
    {
        if (int.TryParse(uacStr, out var uac))
            return (uac & 0x2) != 0;
        return false;
    }

    private static (string Name, bool IsDisabled) GetMemberInfo(LdapConnection conn, string dn)
    {
        try
        {
            var req = new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, "sAMAccountName", "userAccountControl");
            var resp = (SearchResponse)conn.SendRequest(req);
            if (resp.Entries.Count > 0)
            {
                var entry = resp.Entries[0];
                var sam = entry.Attributes["sAMAccountName"]?[0]?.ToString();
                var uac = entry.Attributes["userAccountControl"]?[0]?.ToString();
                var disabled = IsDisabledUac(uac);
                if (string.IsNullOrEmpty(sam))
                {
                    var cn = entry.Attributes["name"]?[0]?.ToString() ?? RdnValue(dn);
                    return (cn, disabled);
                }
                return (sam, disabled);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "解析组成员信息失败");
        }

        return (RdnValue(dn), false);
    }

    private static string RdnValue(string dn)
    {
        if (string.IsNullOrWhiteSpace(dn)) return "";
        var first = dn.Split(',')[0];
        var idx = first.IndexOf('=');
        return idx >= 0 ? first.Substring(idx + 1) : dn;
    }

    public static string GenerateHtmlReport(List<ComplianceCheckItem> checks, string? dbPath = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<html><head><meta charset='utf-8'><style>");
        sb.AppendLine("body{font-family:Arial;margin:20px;} table{border-collapse:collapse;width:100%;margin-bottom:20px;}");
        sb.AppendLine("th,td{border:1px solid #ddd;padding:8px;vertical-align:top;} th{background:#0078D7;color:white;}");
        sb.AppendLine(".pass{color:#28A745;font-weight:bold;} .fail{color:#DC3545;font-weight:bold;} .warn{color:#FFC107;font-weight:bold;}");
        sb.AppendLine(".accounts{max-height:120px;overflow-y:auto;word-break:break-all;font-size:12px;}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine($"<h2>AD 域合规审计报告</h2><p>生成时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}</p>");

        sb.AppendLine("<h3>合规检查结果（已排除禁用账户）</h3><table><tr><th>类别</th><th>检查项</th><th>状态</th><th>详情</th><th>涉及账户</th></tr>");
        foreach (var c in checks)
        {
            var cls = c.Status == "Pass" ? "pass" : (c.Status == "Warning" ? "warn" : "fail");
            var accountsCell = "";
            if (c.AffectedAccounts != null && c.AffectedAccounts.Count > 0)
            {
                var distinct = c.AffectedAccounts.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().ToList();
                if (distinct.Count > 0)
                {
                    var inner = string.Join(", ", distinct.Select(a => WebUtility.HtmlEncode(a)));
                    accountsCell = $"<div class='accounts'>{inner}</div>";
                }
            }
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(c.Category)}</td><td>{WebUtility.HtmlEncode(c.Name)}</td><td class='{cls}'>{c.Status}</td><td>{WebUtility.HtmlEncode(c.Detail)}</td><td>{accountsCell}</td></tr>");
        }
        sb.AppendLine("</table>");

        sb.AppendLine("<h3>操作审计日志 (最近 30 天，最近 200 条)</h3><table><tr><th>时间</th><th>操作员</th><th>操作</th><th>目标</th><th>结果</th><th>DC</th><th>演练</th></tr>");
        var auditRecords = new List<AuditLogRecord>();
        if (!string.IsNullOrEmpty(dbPath) && File.Exists(dbPath))
        {
            try
            {
                var store = new AuditLogStore(dbPath);
                auditRecords = store.QueryRecent(30, 200);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "读取审计日志失败，报告中的审计部分留空");
            }
        }
        if (auditRecords.Count == 0)
        {
            sb.AppendLine("<tr><td colspan='7'>暂无历史审计记录</td></tr>");
        }
        else
        {
            foreach (var r in auditRecords)
            {
                sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(r.Timestamp)}</td><td>{WebUtility.HtmlEncode(r.Operator)}</td><td>{WebUtility.HtmlEncode(r.Operation)}</td><td>{WebUtility.HtmlEncode(r.Target)}</td><td>{WebUtility.HtmlEncode(r.Result)}</td><td>{WebUtility.HtmlEncode(r.Dc)}</td><td>{(r.Simulated ? "是" : "")}</td></tr>");
            }
        }
        sb.AppendLine("</table></body></html>");
        return sb.ToString();
    }
}