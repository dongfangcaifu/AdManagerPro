using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Tools.PasswordExpiry;

public sealed record ExpiringUser(
    string Dn,
    string SamAccountName,
    string DisplayName,
    DateTime? ExpiryUtc,
    int? DaysRemaining,
    string StatusText);

public sealed class PasswordExpiryService
{
    private readonly DomainSessionManager _sessions;

    public PasswordExpiryService(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<List<ExpiringUser>> QueryExpiringAsync(
        DomainProfile profile, int withinDays, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var now = DateTime.UtcNow;
        var threshold = now.AddDays(withinDays);

        return await session.ExecuteAsync(conn =>
        {
            // 筛选：未禁用，且密码未设为永不过期
            var filter = "(&(objectClass=user)(objectCategory=person)" +
                         "(!(userAccountControl:1.2.840.113556.1.4.803:=2))" +
                         "(!(userAccountControl:1.2.840.113556.1.4.803:=65536)))";

            var req = new SearchRequest(profile.EffectiveBaseDn, filter,
                SearchScope.Subtree, "distinguishedName", "sAMAccountName",
                "displayName", "msDS-UserPasswordExpiryTimeComputed");
            req.Controls.Add(new PageResultRequestControl(1000));

            var list = new List<ExpiringUser>();
            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry e in resp.Entries)
                {
                    var raw = e.Attributes["msDS-UserPasswordExpiryTimeComputed"]?[0]?.ToString();
                    if (!long.TryParse(raw, out var ft)) continue;

                    if (ft <= 0 || ft == long.MinValue || ft == long.MaxValue) continue;

                    var expiry = DateTime.FromFileTimeUtc(ft);
                    if (expiry.Year < 2000) continue;

                    var days = (int)Math.Ceiling((expiry - now).TotalDays);
                    
                    // 如果已经过期，或者在未来 withinDays 内过期，都保留
                    if (days > 0 && expiry > threshold) continue;

                    string statusText;
                    if (days < 0)
                        statusText = $"已过期 {Math.Abs(days)} 天";
                    else if (days == 0)
                        statusText = "今天过期";
                    else
                        statusText = $"剩余 {days} 天";

                    list.Add(new ExpiringUser(
                        e.DistinguishedName,
                        e.Attributes["sAMAccountName"]?[0]?.ToString() ?? "",
                        e.Attributes["displayName"]?[0]?.ToString() ?? "",
                        expiry, days, statusText));
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return list.OrderBy(x => x.DaysRemaining).ToList();
        }, ct);
    }
}