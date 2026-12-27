using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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

    public async Task<List<DiagStep>> RunAsync(DomainProfile p, string user, string pwd, CancellationToken ct)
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
        }

        // 2. DC 定位（nltest，单标签域无 SRV 时也能给出定位诊断）
        await RunNltestAsync(p.DomainDns, steps, ct);

        if (cands.Count == 0)
            return steps;

        // 3. TCP 连通性检测（首选 LDAP/LDAPS 端口）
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
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "域控制器 TCP 连通性探测失败");
            }
        }

        if (activeHost == null)
        {
            steps.Add(new DiagStep("TCP 连通性", DiagStatus.Fail, "所有候选 DC 均超时无法连通"));
            return steps;
        }

        // 4. 关键端口检查（389/636/88/445）
        await RunPortChecksAsync(activeHost, steps, ct);

        // 5. LDAP 绑定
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

                conn.Timeout = TimeSpan.FromSeconds(3);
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
            return steps;
        }

        // 6. LDAPS 证书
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
                        steps.Add(new DiagStep("LDAPS 证书",
                            ok ? DiagStatus.Pass : DiagStatus.Fail,
                            ok ? c?.Subject ?? "OK" : errors.ToString()));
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

    private static async Task RunNltestAsync(string domain, List<DiagStep> steps, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            steps.Add(new DiagStep("DC 定位 (nltest)", DiagStatus.Skip, "域名为空"));
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nltest.exe",
                Arguments = $"/dsgetdc:{domain}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                steps.Add(new DiagStep("DC 定位 (nltest)", DiagStatus.Fail, "无法启动 nltest"));
                return;
            }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
            await proc.WaitForExitAsync(timeoutCts.Token);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            var ok = proc.ExitCode == 0 && stdout.IndexOf("DC:", StringComparison.OrdinalIgnoreCase) >= 0;
            var detail = ok
                ? FirstLineContains(stdout, "DC:")
                : FirstNonEmpty(stderr, stdout, "nltest 执行失败或未安装");

            steps.Add(new DiagStep("DC 定位 (nltest)", ok ? DiagStatus.Pass : DiagStatus.Fail, detail));
        }
        catch (OperationCanceledException)
        {
            steps.Add(new DiagStep("DC 定位 (nltest)", DiagStatus.Fail, "nltest 执行超时"));
        }
        catch (Exception ex)
        {
            steps.Add(new DiagStep("DC 定位 (nltest)", DiagStatus.Fail, ex.Message));
        }
    }

    private static async Task RunPortChecksAsync(string host, List<DiagStep> steps, CancellationToken ct)
    {
        foreach (var port in new[] { 389, 636, 88, 445 })
        {
            var ok = await TestTcpAsync(host, port, 3000, ct);
            steps.Add(new DiagStep(
                $"端口 {port} ({host})",
                ok ? DiagStatus.Pass : DiagStatus.Fail,
                ok ? "可达" : "不可达"));
        }
    }

    private static async Task<bool> TestTcpAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            var task = tcp.ConnectAsync(host, port);
            var completed = await Task.WhenAny(task, Task.Delay(timeoutMs, ct));
            return completed == task && tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }

    private static string FirstLineContains(string text, string keyword)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(l => l.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)?.Trim()
            ?? "";
    }
}