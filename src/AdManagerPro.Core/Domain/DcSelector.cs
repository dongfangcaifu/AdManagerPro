using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using DnsClient;
using DnsClient.Protocol;

namespace AdManagerPro.Core.Domain;

public sealed record DcCandidate(string Host, int Priority, string Addresses = "");

public sealed class DcSelector
{
    private readonly LookupClient _dns = new();

    public async Task<IReadOnlyList<DcCandidate>> GetCandidateDcsAsync(
        DomainProfile p, CancellationToken ct)
    {
        var result = new List<DcCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (p.PreferredDcs != null)
        {
            foreach (var dc in p.PreferredDcs)
            {
                var host = NormalizeHost(dc);
                if (string.IsNullOrWhiteSpace(host)) continue;
                if (!seen.Add(host)) continue;
                var ips = await ResolveHostIpsAsync(host, ct);
                result.Add(new DcCandidate(host, 0, ips));
            }
        }

        var domain = p.DomainDns?.Trim().TrimEnd('.') ?? "";
        if (!string.IsNullOrEmpty(domain))
        {
            await TryAddSrvAsync($"_ldap._tcp.dc._msdcs.{domain}", result, seen, ct);
            if (result.Count == 0)
                await TryAddSrvAsync($"_ldap._tcp.{domain}", result, seen, ct);
        }

        return result;
    }

    private static string NormalizeHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var s = value.Trim();
        var space = s.IndexOf(' ');
        if (space > 0) s = s.Substring(0, space);
        var paren = s.IndexOf('(');
        if (paren > 0) s = s.Substring(0, paren).Trim();
        return s.TrimEnd('.');
    }

    private async Task TryAddSrvAsync(string query, List<DcCandidate> result, HashSet<string> seen, CancellationToken ct)
    {
        try
        {
            var srv = await _dns.QueryAsync(query, QueryType.SRV, cancellationToken: ct);
            foreach (var rec in srv.Answers.SrvRecords()
                         .OrderBy(r => r.Priority).ThenBy(r => r.Weight))
            {
                var host = rec.Target.Value.TrimEnd('.');
                if (string.IsNullOrWhiteSpace(host)) continue;
                if (!seen.Add(host)) continue;
                var ips = await ResolveHostIpsAsync(host, ct);
                result.Add(new DcCandidate(host, rec.Priority, ips));
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "解析 SRV 记录失败");
        }
    }

    private async Task<string> ResolveHostIpsAsync(string host, CancellationToken ct)
    {
        try
        {
            var a = await _dns.QueryAsync(host, QueryType.A, cancellationToken: ct);
            var ips = a.Answers.OfType<ARecord>().Select(r => r.Address.ToString()).Distinct().ToList();
            if (ips.Count > 0) return string.Join(", ", ips);

            var aaaa = await _dns.QueryAsync(host, QueryType.AAAA, cancellationToken: ct);
            var ips6 = aaaa.Answers.OfType<AaaaRecord>().Select(r => r.Address.ToString()).Distinct().ToList();
            return string.Join(", ", ips6);
        }
        catch { return ""; }
    }
}