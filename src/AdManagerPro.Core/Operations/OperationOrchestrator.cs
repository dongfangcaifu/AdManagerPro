using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Operations;

public sealed class OperationOrchestrator
{
    private readonly DomainSessionManager _sessions;
    private readonly Dictionary<string, IAdOperation> _ops;
    private readonly AuditLogStore _audit;

    /// <summary>桌面端全局演练开关。服务端批量任务请改用 5 参重载，勿依赖此可变属性。</summary>
    public bool Simulate { get; set; }

    /// <summary>审批门禁。两种写法都兼容：Approval.RequireApproval / RequireApproval。</summary>
    public ApprovalGate Approval { get; } = new();

    public bool RequireApproval
    {
        get => Approval.RequireApproval;
        set => Approval.RequireApproval = value;
    }

    public OperationOrchestrator(
        DomainSessionManager sessions,
        IEnumerable<IAdOperation> ops,
        AuditLogStore audit)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        if (ops == null) throw new ArgumentNullException(nameof(ops));
        _ops = ops.ToDictionary(o => o.Name, StringComparer.OrdinalIgnoreCase);
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>交互式调用：演练/审批状态取自实例属性。</summary>
    public Task<OperationResult> ExecuteAsync(
        DomainProfile profile, OperationRequest req, CancellationToken ct)
        => ExecuteCoreAsync(profile, req, Simulate, Approval.RequireApproval, ct);

    /// <summary>
    /// 显式传参调用（服务端定时任务专用）。
    /// 不读写实例上的 Simulate / RequireApproval，避免多任务并发时互相踩状态。
    /// </summary>
    public Task<OperationResult> ExecuteAsync(
        DomainProfile profile, OperationRequest req, bool simulate, bool requireApproval, CancellationToken ct)
        => ExecuteCoreAsync(profile, req, simulate, requireApproval, ct);

    private async Task<OperationResult> ExecuteCoreAsync(
        DomainProfile profile, OperationRequest req, bool simulate, bool requireApproval, CancellationToken ct)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        if (req == null) throw new ArgumentNullException(nameof(req));

        string? dc = null;
        try
        {
            // 1) 未知操作：同样要写审计，否则可被用来静默探测操作名
            if (!_ops.TryGetValue(req.OperationName, out var op))
            {
                SafeAudit(req, "未知操作", dc, simulate);
                return OperationResult.Fail($"未知操作: {req.OperationName}");
            }

            // 2) 审批门禁：未审批一律拒绝执行
            if (requireApproval && !Approval.IsApproved(req.OperationName))
            {
                SafeAudit(req, "未审批拒绝", dc, simulate);
                return OperationResult.Fail("操作未通过审批，已拒绝执行");
            }

            // 3) 演练模式：不建立连接、不触碰目标 DC
            if (simulate)
            {
                SafeAudit(req, "演练模式拦截", dc, true);
                return OperationResult.DryRun($"演练：{req.OperationName} -> {req.TargetDn}（未实际执行）");
            }

            // 4) 真实执行
            var session = _sessions.GetOrCreate(profile);
            var conn = await session.GetConnectionAsync(ct).ConfigureAwait(false);
            dc = session.CurrentDc;

            // 与 IAdOperation 的四参签名保持一致：conn / req / simulate / ct
            var result = await op.ExecuteAsync(conn, req, false, ct).ConfigureAwait(false);

            // LDAP 断线自动重试：Operation 内部 catch 了 LdapException 并转成失败结果，
            // 这里通过 Message 字符串识别断线类型，重连后重试一次。
            if (!result.Success && IsLdapDisconnect(result.Message))
            {
                try
                {
                    Serilog.Log.Warning("LDAP 断线，重连后重试一次 op={Op} target={Target}",
                        req.OperationName, req.TargetDn);
                    await session.ReconnectAsync(ct).ConfigureAwait(false);
                    conn = await session.GetConnectionAsync(ct).ConfigureAwait(false);
                    dc = session.CurrentDc;
                    result = await op.ExecuteAsync(conn, req, false, ct).ConfigureAwait(false);
                }
                catch (Exception retryEx)
                {
                    Serilog.Log.Error(retryEx, "断线重试仍失败 op={Op}", req.OperationName);
                    result = OperationResult.Fail($"断线重试失败: {retryEx.Message}");
                }
            }

            SafeAudit(req, result.Success ? "成功" : $"失败: {result.Message}", dc, false);
            return result;
        }
        catch (OperationCanceledException)
        {
            SafeAudit(req, "已取消", dc, false);
            throw;
        }
        catch (Exception ex)
        {
            SafeAudit(req, $"异常: {ex.GetType().Name}: {ex.Message}", dc, false);
            return OperationResult.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>从 OperationResult.Message 里识别 LDAP 断线类错误。</summary>
    private static bool IsLdapDisconnect(string? message)
    {
        if (string.IsNullOrEmpty(message)) return false;
        return message.Contains("000004DC", StringComparison.OrdinalIgnoreCase)
            || message.Contains("successful bind", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 审计写入失败绝不能阻断主流程，但也绝不能静默吞掉——必须落到 Serilog。
    /// </summary>
    private void SafeAudit(OperationRequest req, string result, string? dc, bool simulated)
    {
        try
        {
            _audit.Append(req.OperationName, req.TargetDn, result, dc ?? string.Empty, simulated);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex,
                "审计写入失败 op={Op} target={Target} result={Result} dc={Dc}",
                req.OperationName, req.TargetDn, result, dc ?? "");
        }
    }
}