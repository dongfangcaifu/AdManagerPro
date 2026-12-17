using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Reports;

public sealed class AdReportSource : IReportSource
{
    private readonly DomainSessionManager _sessions;
    public string SourceName => "Active Directory";

    public AdReportSource(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<IReadOnlyList<Dictionary<string, string>>> QueryAsync(DomainProfile profile, ReportDefinition def, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        var attrs = def.Columns.Select(c => c.Attribute).Distinct().ToArray();

        return await session.ExecuteAsync(conn =>
        {
            var filter = string.IsNullOrWhiteSpace(def.LdapFilterSuffix) 
                ? def.ObjectFilter 
                : $"(&{def.ObjectFilter}{def.LdapFilterSuffix})";
                
            var req = new SearchRequest(profile.EffectiveBaseDn, filter, SearchScope.Subtree, attrs);
            req.Controls.Add(new PageResultRequestControl(1000));

            var rows = new List<Dictionary<string, string>>();
            while (true)
            {
                var resp = (SearchResponse)conn.SendRequest(req);
                foreach (SearchResultEntry e in resp.Entries)
                {
                    var row = new Dictionary<string, string>();
                    foreach (var col in def.Columns)
                    {
                        var a = e.Attributes[col.Attribute];
                        row[col.Key] = a?.Count > 0 ? a[0]?.ToString() ?? "" : "";
                    }
                    row["__dn"] = e.DistinguishedName;
                    rows.Add(row);
                }
                var page = resp.Controls.OfType<PageResultResponseControl>().FirstOrDefault();
                if (page == null || page.Cookie.Length == 0) break;
                req.Controls.OfType<PageResultRequestControl>().First().Cookie = page.Cookie;
            }
            return rows;
        }, ct);
    }
}