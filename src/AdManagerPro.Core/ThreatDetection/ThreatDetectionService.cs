using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.ThreatDetection;

public class PrivilegedUserRecord
{
    public string GroupName { get; set; } = "";
    public string SamAccountName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsEnabled { get; set; }
    public bool IsPasswordNeverExpires { get; set; }
    public string LastLogon { get; set; } = "";
    public string RiskLevel { get; set; } = "Low"; // High / Medium / Low
}

public class LockedAccountRecord
{
    public string SamAccountName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string LockoutTime { get; set; } = "";
    public string Dn { get; set; } = "";
}

public class ThreatDetectionService
{
    private readonly DomainSessionManager _sessions;
    public ThreatDetectionService(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<List<PrivilegedUserRecord>> AuditPrivilegedGroupsAsync(DomainProfile profile, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var results = new List<PrivilegedUserRecord>();
        var privilegedGroups = new[] { "Domain Admins", "Enterprise Admins", "Schema Admins", "Administrators" };

        await session.ExecuteAsync(conn =>
        {
            foreach (var group in privilegedGroups)
            {
                try
                {
                    var req = new SearchRequest(profile.EffectiveBaseDn,
                        $"(&(objectClass=group)(cn={group}))", SearchScope.Subtree, "member");
                    var resp = (SearchResponse)conn.SendRequest(req);
                    if (resp.Entries.Count == 0) continue;

                    var members = resp.Entries[0].Attributes["member"];
                    if (members == null) continue;

                    foreach (var m in members.GetValues(typeof(string)))
                    {
                        var dn = m.ToString();
                        if (string.IsNullOrEmpty(dn)) continue;

                        // 获取用户属性
                        var userReq = new SearchRequest(dn, "(objectClass=user)", SearchScope.Base,
                            "sAMAccountName", "displayName", "userAccountControl", "lastLogonTimestamp");
                        var userResp = (SearchResponse)conn.SendRequest(userReq);
                        if (userResp.Entries.Count == 0) continue;

                        var entry = userResp.Entries[0];
                        var uac = int.TryParse(entry.Attributes["userAccountControl"]?[0]?.ToString(), out var u) ? u : 0;
                        var isEnabled = (uac & 0x2) == 0;
                        var isPwdNeverExpires = (uac & 0x10000) != 0;
                        var lastLogonRaw = entry.Attributes["lastLogonTimestamp"]?[0]?.ToString();
                        
                        DateTime? lastLogon = null;
                        if (long.TryParse(lastLogonRaw, out var ft) && ft > 0)
                            lastLogon = DateTime.FromFileTimeUtc(ft).ToLocalTime();

                        var risk = "Low";
                        if (!isEnabled) risk = "High"; // 已禁用的特权账户极度危险
                        else if (isPwdNeverExpires) risk = "High";
                        else if (lastLogon == null || lastLogon < DateTime.Now.AddDays(-90)) risk = "Medium";

                        results.Add(new PrivilegedUserRecord
                        {
                            GroupName = group,
                            SamAccountName = entry.Attributes["sAMAccountName"]?[0]?.ToString() ?? "",
                            DisplayName = entry.Attributes["displayName"]?[0]?.ToString() ?? "",
                            IsEnabled = isEnabled,
                            IsPasswordNeverExpires = isPwdNeverExpires,
                            LastLogon = lastLogon?.ToString("yyyy-MM-dd HH:mm") ?? "从未登录",
                            RiskLevel = risk
                        });
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "检查特权组成员失败");
                }
            }
            return true;
        }, ct);

        return results.OrderByDescending(x => x.RiskLevel == "High")
                      .ThenByDescending(x => x.RiskLevel == "Medium")
                      .ToList();
    }

    public class SpnRiskRecord
    {
        public string SamAccountName { get; set; } = "";
        public string Spn { get; set; } = "";
        public string PasswordNeverExpires { get; set; } = "";
        public string RiskLevel { get; set; } = "";
    }

    public class DelegationRecord
    {
        public string ObjectName { get; set; } = "";
        public string ObjectType { get; set; } = "";
        public string DelegationType { get; set; } = "";
        public string TargetService { get; set; } = "";
    }

    public async Task<List<SpnRiskRecord>> AuditSpnExposureAsync(DomainProfile profile, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var list = new List<SpnRiskRecord>();

        await session.ExecuteAsync(conn =>
        {
            // 查找设置了 SPN 且非计算机对象的账户
            var filter = "(&(objectClass=user)(objectCategory=person)(servicePrincipalName=*))";
            var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree,
                "sAMAccountName", "servicePrincipalName", "userAccountControl");
            req.Controls.Add(new PageResultRequestControl(1000));

            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var uac = int.TryParse(entry.Attributes["userAccountControl"]?[0]?.ToString(), out var u) ? u : 0;
                    var neverExpires = (uac & 0x10000) != 0;
                    
                    var spns = entry.Attributes["servicePrincipalName"]?.GetValues(typeof(string)).Cast<string>().ToList() ?? new List<string>();
                    var spnStr = string.Join(", ", spns);

                    list.Add(new SpnRiskRecord
                    {
                        SamAccountName = entry.Attributes["sAMAccountName"]?[0]?.ToString() ?? "",
                        Spn = spnStr,
                        PasswordNeverExpires = neverExpires ? "是 (高危)" : "否",
                        RiskLevel = neverExpires ? "High" : "Medium"
                    });
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return true;
        }, ct);

        return list.OrderByDescending(x => x.RiskLevel == "High").ToList();
    }

    public async Task<List<DelegationRecord>> AuditDelegationAsync(DomainProfile profile, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var list = new List<DelegationRecord>();

        await session.ExecuteAsync(conn =>
        {
            // 查找配置了非约束委派或约束委派的对象
            var filter = "(|(userAccountControl:1.2.840.113556.1.4.803:=524288)(msDS-AllowedToDelegateTo=*))";
            var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree,
                "name", "objectClass", "userAccountControl", "msDS-AllowedToDelegateTo", "distinguishedName");
            req.Controls.Add(new PageResultRequestControl(1000));

            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var uac = int.TryParse(entry.Attributes["userAccountControl"]?[0]?.ToString(), out var u) ? u : 0;
                    var isUnconstrained = (uac & 0x80000) != 0;
                    var msDsAllowed = entry.Attributes["msDS-AllowedToDelegateTo"]?.GetValues(typeof(string)).Cast<string>().ToList();
                    
                    var type = entry.Attributes["objectClass"].GetValues(typeof(string)).Cast<string>().Contains("computer") ? "计算机" : "用户";
                    var delegationType = isUnconstrained ? "非约束委派 (极度危险)" : "约束委派";
                    var targets = msDsAllowed != null && msDsAllowed.Any() ? string.Join(", ", msDsAllowed) : "任意服务";

                    list.Add(new DelegationRecord
                    {
                        ObjectName = entry.Attributes["name"]?[0]?.ToString() ?? "",
                        ObjectType = type,
                        DelegationType = delegationType,
                        TargetService = targets
                    });
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return true;
        }, ct);

        return list;
    }
    public async Task<List<LockedAccountRecord>> GetLockedAccountsAsync(DomainProfile profile, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var list = new List<LockedAccountRecord>();

        await session.ExecuteAsync(conn =>
        {
            var filter = "(&(objectClass=user)(lockoutTime>=1))";
            var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree,
                "sAMAccountName", "displayName", "lockoutTime", "distinguishedName");
            req.Controls.Add(new PageResultRequestControl(1000));

            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var lockoutRaw = long.TryParse(entry.Attributes["lockoutTime"]?[0]?.ToString(), out var l) ? l : 0;
                    DateTime? lockoutTime = null;
                    if (lockoutRaw > 0)
                        lockoutTime = DateTime.FromFileTimeUtc(lockoutRaw).ToLocalTime();

                    list.Add(new LockedAccountRecord
                    {
                        SamAccountName = entry.Attributes["sAMAccountName"]?[0]?.ToString() ?? "",
                        DisplayName = entry.Attributes["displayName"]?[0]?.ToString() ?? "",
                        LockoutTime = lockoutTime?.ToString("yyyy-MM-dd HH:mm") ?? "未知",
                        Dn = entry.DistinguishedName
                    });
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return true;
        }, ct);

        return list;
    }
}