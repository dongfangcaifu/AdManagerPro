using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.CrossDomain;

public class DomainTrustRecord
{
    public string SourceDomain { get; set; } = "";
    public string TargetDomain { get; set; } = "";
    public string Direction { get; set; } = ""; // Inbound / Outbound / Bidirectional
    public string TrustType { get; set; } = ""; // Forest / External / ParentChild
    public string Transitive { get; set; } = "";
}

public class CrossDomainDiffItem
{
    public string ObjectType { get; set; } = ""; // User / Computer / Group
    public string Name { get; set; } = "";
    public string ExistsInA { get; set; } = "";
    public string ExistsInB { get; set; } = "";
}

public class CrossDomainService
{
    private readonly DomainSessionManager _sessions;
    public CrossDomainService(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<List<DomainTrustRecord>> GetTrustsAsync(DomainProfile profile, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var list = new List<DomainTrustRecord>();

        await session.ExecuteAsync(conn =>
        {
            var req = new SearchRequest(profile.EffectiveBaseDn, "(objectClass=trustedDomain)", SearchScope.OneLevel,
                "trustPartner", "trustDirection", "trustType", "trustAttributes");
            var resp = (SearchResponse)conn.SendRequest(req);

            foreach (SearchResultEntry entry in resp.Entries)
            {
                var directionRaw = int.TryParse(entry.Attributes["trustDirection"]?[0]?.ToString(), out var d) ? d : 0;
                var typeRaw = int.TryParse(entry.Attributes["trustType"]?[0]?.ToString(), out var t) ? t : 0;
                var attrs = int.TryParse(entry.Attributes["trustAttributes"]?[0]?.ToString(), out var a) ? a : 0;

                list.Add(new DomainTrustRecord
                {
                    SourceDomain = profile.DomainDns,
                    TargetDomain = entry.Attributes["trustPartner"]?[0]?.ToString() ?? "",
                    Direction = directionRaw switch { 1 => "入站 (对方信任我)", 2 => "出站 (我信任对方)", 3 => "双向", _ => "未知" },
                    TrustType = typeRaw switch { 1 => "下游", 2 => "上游", 3 => "林", 4 => "外部", _ => "其他" },
                    Transitive = (attrs & 1) == 1 ? "可传递" : "不可传递"
                });
            }
            return true;
        }, ct);
        return list;
    }

    /// <summary>拉取指定对象的 sAMAccountName 集合，用于跨域比对</summary>
    public async Task<HashSet<string>> FetchNamesAsync(DomainProfile profile, string objectClass, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await session.ExecuteAsync(conn =>
        {
            var req = new SearchRequest(profile.EffectiveBaseDn, $"(objectClass={objectClass})",
                SearchScope.Subtree, "sAMAccountName");
            req.Controls.Add(new PageResultRequestControl(1000));

            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry entry in resp.Entries)
                {
                    var sam = entry.Attributes["sAMAccountName"]?[0]?.ToString();
                    if (!string.IsNullOrEmpty(sam)) set.Add(sam);
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return true;
        }, ct);
        return set;
    }
}