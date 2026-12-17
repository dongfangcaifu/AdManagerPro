using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Tools.StaleObjects;

public sealed record StaleObject(string Dn, string SamAccountName, string ObjectClass, DateTime? LastLogonTimestampUtc, bool Enabled);

public sealed class StaleObjectService
{
    private readonly DomainSessionManager _sessions;
    public StaleObjectService(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<List<StaleObject>> QueryAsync(DomainProfile profile, string objectClass, int daysThreshold, IReadOnlyList<string>? excludeDns, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var cutoff = DateTime.UtcNow.AddDays(-daysThreshold).ToFileTime();

        var filter = $"(&(objectClass={objectClass})(lastLogonTimestamp<={cutoff})(userAccountControl:1.2.840.113556.1.4.803:=2)!=TRUE)";

        return await session.ExecuteAsync(conn =>
        {
            var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree, "distinguishedName", "sAMAccountName", "lastLogonTimestamp", "userAccountControl");
            req.Controls.Add(new PageResultRequestControl(1000));

            var list = new List<StaleObject>();
            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry e in resp.Entries)
                {
                    if (excludeDns != null && excludeDns.Any(x => e.DistinguishedName.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;

                    var uac = e.Attributes["userAccountControl"]?[0]?.ToString();
                    var enabled = uac != null && (int.Parse(uac) & 0x2) == 0;
                    DateTime? ts = null;
                    var raw = e.Attributes["lastLogonTimestamp"]?[0]?.ToString();
                    if (long.TryParse(raw, out var ft)) ts = DateTime.FromFileTimeUtc(ft);

                    list.Add(new StaleObject(e.DistinguishedName, e.Attributes["sAMAccountName"]?[0]?.ToString() ?? "", objectClass, ts, enabled));
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return list;
        }, ct);
    }
}