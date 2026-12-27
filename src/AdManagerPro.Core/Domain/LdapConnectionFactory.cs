using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Domain;

public sealed class LdapConnectionFactory
{
    private readonly DcSelector _selector;
    public LdapConnectionFactory(DcSelector selector) => _selector = selector;

    public async Task<(LdapConnection Connection, string Dc, UsernameFormat Format)> ConnectAsync(
        DomainProfile p, string user, string password, CancellationToken ct)
    {
        var candidates = await _selector.GetCandidateDcsAsync(p, ct);
        if (candidates.Count == 0)
            throw new InvalidOperationException("未能发现任何候选域控制器（DNS SRV 查询为空）。");

        var errors = new List<string>();
        var formats = BuildFormats(p, user);

        foreach (var dc in candidates)
        {
            foreach (var (fmt, userName) in formats)
            {
                try
                {
                    var conn = Build(p, dc.Host, userName, password);
                    conn.Bind();
                    p.LastWorkingFormat = fmt;
                    return (conn, dc.Host, fmt);
                }
                catch (LdapException ex)
                {
                    errors.Add($"[{dc.Host}/{fmt}] code={ex.ErrorCode}: {ex.Message}");
                }
                catch (Exception ex)
                {
                    errors.Add($"[{dc.Host}/{fmt}] {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        throw new AggregateException(
            "所有候选 DC 与用户名格式均绑定失败：\n" + string.Join("\n", errors));
    }

    private static IEnumerable<(UsernameFormat, string)> BuildFormats(DomainProfile p, string user)
    {
        // 如果用户直接输入了带 @ 或 \ 的完整账号，优先且只使用这个
        if (user.Contains('@') || user.Contains('\\'))
        {
            yield return (UsernameFormat.Upn, user);
        }
        else
        {
            // 否则自动尝试两种格式，优先使用 DOMAIN\user（非加域电脑最稳）
            var shortDomain = p.DomainDns.Split('.')[0].ToUpperInvariant();
            yield return (UsernameFormat.DownLevel, $"{shortDomain}\\{user}");
            yield return (UsernameFormat.Upn, $"{user}@{p.DomainDns}");
        }
    }

    private static LdapConnection Build(DomainProfile p, string host, string user, string pass)
    {
        var id = new LdapDirectoryIdentifier(host, p.Port, true, false);
        var conn = new LdapConnection(id)
        {
            // 强制使用 Basic 认证（配合 LDAPS 加密是安全的）
            AuthType = AuthType.Basic,
            Credential = new NetworkCredential(user, pass)
        };
        
        conn.SessionOptions.SecureSocketLayer = p.UseLdaps;
        conn.SessionOptions.ProtocolVersion = 3;
        conn.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
        conn.Timeout = TimeSpan.FromSeconds(15); // 缩短超时，快速跳过坏掉的 DC
        
        if (p.UseLdaps && p.AllowUntrustedCert)
        {
            // 仅在用户显式允许时跳过证书验证
            conn.SessionOptions.VerifyServerCertificate = (_, _) => true;
        }
        
        return conn;
    }
}