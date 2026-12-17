using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Diagnostics;

public enum DiagStatus { Pass, Fail, Skip }

public sealed record DiagStep(string Name, DiagStatus Status, string Detail);

public sealed class ConnectivityDiagnostics
{
    private readonly DcSelector _selector = new();

    public async Task<List<DiagStep>> RunAsync(DomainProfile p, string user, string pwd,
        CancellationToken ct)
    {
        var steps = new List<DiagStep>();

        // 1. DNS 发现
        List<DcCandidate> cands = new();
        try
        {
            cands = (await _selector.GetCandidateDcsAsync(p, ct)).ToList();
            if (cands.Count > 0)
                steps.Add(new DiagStep("DNS 发现", DiagStatus.Pass, $"发现 {cands.Count} 个候选 DC"));
            else
                steps.Add(new DiagStep("DNS 发现", DiagStatus.Fail, "SRV 查询无结果"));
        }
        catch (Exception ex)
        {
            steps.Add(new DiagStep("DNS 发现", DiagStatus.Fail, ex.Message));
            return steps;
        }

        if (cands.Count == 0) return steps;

        // 2. TCP 连通性检测 (自动遍历，寻找第一个能通的 DC)
        string? activeHost = null;
        foreach (var dc in cands)
        {
            try
            {
                using var tcp = new TcpClient();
                var connectTask = tcp.ConnectAsync(dc.Host, p.Port);
                var timeoutTask = Task.Delay(3000, ct);
                if (await Task.WhenAny(connectTask, timeoutTask) == connectTask && tcp.Connected)
                {
                    activeHost = dc.Host;
                    steps.Add(new DiagStep("TCP 连通性", DiagStatus.Pass, $"端口可达 ({activeHost}:{p.Port})"));
                    break;
                }
            }
            catch { /* 忽略死掉的 DC，试下一个 */ }
        }

        if (activeHost == null)
        {
            steps.Add(new DiagStep("TCP 连通性", DiagStatus.Fail, "所有候选 DC 均超时无法连通"));
            return steps;
        }

        // 3. LDAP 绑定 (采用最稳妥的 Basic + DOMAIN\user 格式)
        bool bindSuccess = false;
        string lastBindError = "";
        string finalHost = activeHost;

        foreach (var tryHost in cands.Select(c => c.Host))
        {
            try
            {
                using var conn = new LdapConnection(new LdapDirectoryIdentifier(tryHost, p.Port, true, false));
                conn.SessionOptions.SecureSocketLayer = p.UseLdaps;
                conn.AuthType = AuthType.Basic; 
                
                var shortDomain = p.DomainDns.Split('.')[0].ToUpperInvariant();
                var authUser = user.Contains('\\') || user.Contains('@') ? user : $"{shortDomain}\\{user}";
                
                conn.Credential = new System.Net.NetworkCredential(authUser, pwd);
                
                if (p.UseLdaps) 
                    conn.SessionOptions.VerifyServerCertificate = (_, _) => true; 
                
                conn.Timeout = TimeSpan.FromSeconds(3); // 快速失败
                conn.Bind();
                
                bindSuccess = true;
                finalHost = tryHost;
                break;
            }
            catch (Exception ex)
            {
                lastBindError = ex.Message;
            }
        }

        if (bindSuccess)
        {
            steps.Add(new DiagStep("LDAP 绑定", DiagStatus.Pass, $"认证成功 ({finalHost})"));
        }
        else
        {
            steps.Add(new DiagStep("LDAP 绑定", DiagStatus.Fail, $"所有 DC 均拒绝登录：{lastBindError}"));
            return steps; // 如果登录都失败了，后面的证书测试没必要做了
        }

        // 4. LDAPS 证书独立检测（基于最终连上的 DC）
        if (!p.UseLdaps)
        {
            steps.Add(new DiagStep("LDAPS 证书", DiagStatus.Skip, "未启用 LDAPS"));
        }
        else
        {
            try
            {
                using var tcp = new TcpClient(finalHost, 636);
                using var ssl = new SslStream(tcp.GetStream(), false,
                    (_, cert, _, errors) =>
                    {
                        var c = cert as X509Certificate2;
                        var ok = errors == SslPolicyErrors.None;
                        
                        // 记录真实错误给 UI 看
                        steps.Add(new DiagStep("LDAPS 证书",
                            ok ? DiagStatus.Pass : DiagStatus.Fail,
                            ok ? c?.Subject ?? "OK" : errors.ToString()));
                        
                        // 强制握手成功
                        return true; 
                    });
                await ssl.AuthenticateAsClientAsync(finalHost);
            }
            catch (Exception ex)
            {
                if (steps.All(s => s.Name != "LDAPS 证书"))
                    steps.Add(new DiagStep("LDAPS 证书", DiagStatus.Fail, ex.Message));
            }
        }

        return steps;
    }
}