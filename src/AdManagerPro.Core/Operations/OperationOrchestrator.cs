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
    private readonly ApprovalStore _approvalStore;

    /// <summary>桌面端全局演练开关。服务端批量任务请改用 5 参重载，勿依赖此可变属性。</summary>
    public bool Simulate { get; set; }

    /// <summary>是否启用审批门禁。</summary>
    public bool RequireApproval { get; set; }

    public OperationOrchestrator(
        DomainSessionManager sessions,
        IEnumerable<IAdOperation> ops,
        AuditLogStore audit,
        ApprovalStore approvalStore)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        if (ops == null) throw new ArgumentNullException(nameof(ops));
        _ops = ops.ToDictionary(o => o.Name, StringComparer.OrdinalIgnoreCase);
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _approvalStore = approvalStore ?? throw new ArgumentNullException(nameof(approvalStore));
    }

    /// <summary>交互式调用：演练/审批状态取自实例属性。</summary>
    public Task<OperationResult> ExecuteAsync(DomainProfile profile, OperationRequest req, CancellationToken ct)
        => ExecuteCoreAsync(profile, req, Simulate, RequireApproval, ct);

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
            // 1) 未知操作
            if (!_ops.TryGetValue(req.OperationName, out var op))
            {
                SafeAudit(req, "未知操作", dc, simulate);
                return OperationResult.Fail($"未知操作: {req.OperationName}");
            }

            // 2) 演练模式：不建立连接、不消耗审批、不触碰 DC
            if (simulate)
            {
                SafeAudit(req, "演练模式拦截", dc, true);
                return OperationResult.DryRun($"演练：{req.OperationName} -> {req.TargetDn}（未实际执行）");
            }

            // 3) 审批门禁：提交待审批单；同一 (域, 操作, 目标) 已有 Pending 时复用，避免每轮定时任务都新建一张
            if (requireApproval)
            {
                var pending = _approvalStore.FindPending(profile.Id, req.OperationName, req.TargetDn);
                if (pending != null)
                {
                    var existingShortId = ShortId(pending.Id);
                    SafeAudit(req, $"合并到已有待审批单 (ID: {existingShortId})", dc, false);
                    return OperationResult.Fail($"该操作已有待审批请求 (ID: {existingShortId})，请到审批中心处理");
                }

                var approvalReq = new ApprovalRequest
                {
                    OperationName = req.OperationName,
                    DomainId = profile.Id,
                    TargetDn = req.TargetDn,
                    Parameters = new Dictionary<string, string>(req.Parameters),
                    Simulate = false
                };
                _approvalStore.Create(approvalReq);

                var shortId = ShortId(approvalReq.Id);
                SafeAudit(req, $"已提交审批 (ID: {shortId})", dc, false);
                return OperationResult.Fail($"操作已提交审批，请到审批中心处理 (ID: {shortId})");
            }

            // 4) 真实执行：会话级串行；请求发出后若失败绝不重放（重试语义见 DomainSession.ExecuteCoreAsync）
            var session = _sessions.GetOrCreate(profile);
            var result = await session
                .ExecuteTaskAsync(conn => op.ExecuteAsync(conn, req, false, ct), ct)
                .ConfigureAwait(false);
            dc = session.CurrentDc;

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
            // 异常必须落审计，且保留类型信息，便于事后追溯
            SafeAudit(req, $"异常: {ex.GetType().Name}: {ex.Message}", dc, false);
            return OperationResult.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string ShortId(string id)
        => id.Length <= 8 ? id : id.Substring(0, 8);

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
