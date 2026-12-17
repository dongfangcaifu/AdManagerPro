using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Compliance;

public class ComplianceCheckItem
{
    public string Category { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = ""; // Pass / Fail / Warning
    public string Detail { get; set; } = "";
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
        catch (Exception ex) { results.Add(new ComplianceCheckItem { Category = "密码策略", Name = "查询失败", Status = "Fail", Detail = ex.Message }); }

        // 2. 特权组检查
        var privilegedGroups = new[] { "Domain Admins", "Enterprise Admins", "Schema Admins" };
        foreach (var group in privilegedGroups)
        {
            try
            {
                await session.ExecuteAsync(conn =>
                {
                    var req = new SearchRequest(profile.EffectiveBaseDn, $"(&(objectClass=group)(cn={group}))", SearchScope.Subtree, "member");
                    var resp = (SearchResponse)conn.SendRequest(req);
                    var count = resp.Entries.Count > 0 && resp.Entries[0].Attributes["member"] != null ? resp.Entries[0].Attributes["member"].Count : 0;
                    results.Add(new ComplianceCheckItem { Category = "特权账户", Name = $"{group} 成员数量", Status = count <= 3 ? "Pass" : "Warning", Detail = $"{count} 人" });
                    return true;
                }, ct);
            }
            catch { }
        }

        // 3. 闲置账户 (90 天未登录)
        try
        {
            await session.ExecuteAsync(conn =>
            {
                var cutoff = DateTime.UtcNow.AddDays(-90).ToFileTime();
                var filter = $"(&(objectClass=user)(objectCategory=person)(!(userAccountControl:1.2.840.113556.1.4.803:=2))(lastLogonTimestamp<={cutoff}))";
                var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree, "sAMAccountName");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                results.Add(new ComplianceCheckItem { Category = "账户卫生", Name = "超过 90 天未登录的已启用账户", Status = resp.Entries.Count == 0 ? "Pass" : "Warning", Detail = $"{resp.Entries.Count} 个" });
                return true;
            }, ct);
        }
        catch { }

        // 4. 密码永不过期账户
        try
        {
            await session.ExecuteAsync(conn =>
            {
                var filter = "(&(objectClass=user)(objectCategory=person)(userAccountControl:1.2.840.113556.1.4.803:=65536))";
                var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree, "sAMAccountName");
                req.Controls.Add(new PageResultRequestControl(1000));
                var resp = (SearchResponse)conn.SendRequest(req);
                results.Add(new ComplianceCheckItem { Category = "账户卫生", Name = "密码永不过期的账户", Status = resp.Entries.Count == 0 ? "Pass" : "Fail", Detail = $"{resp.Entries.Count} 个" });
                return true;
            }, ct);
        }
        catch { }

        return results;
    }

    public static string GenerateHtmlReport(List<ComplianceCheckItem> checks, string? dbPath = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<html><head><meta charset='utf-8'><style>");
        sb.AppendLine("body{font-family:Arial;margin:20px;} table{border-collapse:collapse;width:100%;margin-bottom:20px;}");
        sb.AppendLine("th,td{border:1px solid #ddd;padding:8px;} th{background:#0078D7;color:white;}");
        sb.AppendLine(".pass{color:#28A745;font-weight:bold;} .fail{color:#DC3545;font-weight:bold;} .warn{color:#FFC107;font-weight:bold;}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine($"<h2>AD 域合规审计报告</h2><p>生成时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}</p>");

        sb.AppendLine("<h3>合规检查结果</h3><table><tr><th>类别</th><th>检查项</th><th>状态</th><th>详情</th></tr>");
        foreach (var c in checks)
        {
            var cls = c.Status == "Pass" ? "pass" : (c.Status == "Warning" ? "warn" : "fail");
            sb.AppendLine($"<tr><td>{c.Category}</td><td>{c.Name}</td><td class='{cls}'>{c.Status}</td><td>{c.Detail}</td></tr>");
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
            catch { }
        }
        if (auditRecords.Count == 0)
        {
            sb.AppendLine("<tr><td colspan='7'>暂无历史审计记录</td></tr>");
        }
        else
        {
            foreach (var r in auditRecords)
            {
                sb.AppendLine($"<tr><td>{r.Timestamp}</td><td>{r.Operator}</td><td>{r.Operation}</td><td>{r.Target}</td><td>{r.Result}</td><td>{r.Dc}</td><td>{(r.Simulated ? "是" : "")}</td></tr>");
            }
        }
        sb.AppendLine("</table></body></html>");
        return sb.ToString();
    }
}