using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using DnsClient;
using DnsClient.Protocol;

namespace AdManagerPro.Core.Domain;

public sealed record DcCandidate(string Host, int Priority);

public sealed class DcSelector
{
    private readonly LookupClient _dns = new();

    public async Task<IReadOnlyList<DcCandidate>> GetCandidateDcsAsync(
        DomainProfile p, CancellationToken ct)
    {
        var result = new List<DcCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dc in p.PreferredDcs)
            if (seen.Add(dc)) result.Add(new DcCandidate(dc, 0));

        var srv = await _dns.QueryAsync("_ldap._tcp.dc._msdcs." + p.DomainDns,
            QueryType.SRV, cancellationToken: ct);
        foreach (var rec in srv.Answers.SrvRecords()
                     .OrderBy(r => r.Priority).ThenBy(r => r.Weight))
        {
            var host = rec.Target.Value.TrimEnd('.');
            if (seen.Add(host)) result.Add(new DcCandidate(host, rec.Priority));
        }

        if (!string.IsNullOrWhiteSpace(p.SiteName) && result.Count > 1)
        {
            var siteDcs = SiteResolver.ResolveSiteDcs(p);
            result = result
                .OrderBy(c => siteDcs.Contains(c.Host, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(c => c.Priority).ToList();
        }
        return result;
    }
}