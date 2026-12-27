using System;
using System.Collections.Concurrent;
using System.Linq;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Domain;

public sealed class DomainSessionManager : IDisposable
{
    private readonly ConcurrentDictionary<string, SessionEntry> _sessions = new();
    private readonly LdapConnectionFactory _factory = new(new DcSelector());

    private sealed record SessionEntry(DomainSession Session, string Fingerprint);

    public DomainSession GetOrCreate(DomainProfile p)
    {
        if (p == null) throw new ArgumentNullException(nameof(p));

        var fp = ComputeFingerprint(p);

        while (true)
        {
            if (_sessions.TryGetValue(p.Id, out var existing))
            {
                if (existing.Fingerprint == fp) return existing.Session;

                // 配置已变：移除旧 session，重建
                if (_sessions.TryRemove(p.Id, out var old))
                {
                    Serilog.Log.Information("DomainProfile 配置变化，重建会话 profileId={Id}", p.Id);
                    old.Session.Dispose();
                }
                continue;
            }

            var session = new DomainSession(p, _factory);
            if (_sessions.TryAdd(p.Id, new SessionEntry(session, fp)))
                return session;
            session.Dispose(); // 并发下被别人抢先添加，放弃新建
        }
    }

    /// <summary>显式失效某个 profile 的会话。修改 profile 后可主动调用。</summary>
    public void Invalidate(string profileId)
    {
        if (_sessions.TryRemove(profileId, out var existing))
        {
            Serilog.Log.Information("显式失效会话 profileId={Id}", profileId);
            existing.Session.Dispose();
        }
    }

    /// <summary>失效所有会话。</summary>
    public void InvalidateAll()
    {
        foreach (var kv in _sessions)
        {
            if (_sessions.TryRemove(kv.Key, out var existing))
                existing.Session.Dispose();
        }
    }

    /// <summary>影响连接行为的字段指纹。LastWorkingFormat 是运行时状态，不纳入。</summary>
    private static string ComputeFingerprint(DomainProfile p)
    {
        var dcs = p.PreferredDcs == null
            ? ""
            : string.Join(",", p.PreferredDcs.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        return $"{p.Username}|{p.DomainDns}|{p.Port}|{p.UseLdaps}|{p.EncryptedPassword}|{dcs}|{p.AllowUntrustedCert}";
    }

    public DomainProfile? TryGetProfile(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        return _sessions.TryGetValue(id, out var entry) ? entry.Session.Profile : null;
    }

    public void Dispose()
    {
        foreach (var s in _sessions.Values) s.Session.Dispose();
        _sessions.Clear();
    }
}