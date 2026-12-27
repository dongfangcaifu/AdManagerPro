using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;

namespace AdManagerPro.Core.Operations;

public sealed class ApprovalService
{
    private readonly ApprovalStore _store;
    private readonly OperationOrchestrator _orchestrator;
    private readonly DomainSessionManager _sessions;
    private readonly ProfileStore _profiles;

    public ApprovalService(
        ApprovalStore store,
        OperationOrchestrator orchestrator,
        DomainSessionManager sessions,
        ProfileStore profiles)
    {
        _store = store;
        _orchestrator = orchestrator;
        _sessions = sessions;
        _profiles = profiles;
    }

        public ApprovalQueryResult Query(
        ApprovalStatus? status = null,
        string? operationFilter = null,
        string? requestedByFilter = null,
        DateTime? since = null,
        int pageIndex = 0,
        int pageSize = 50)
        => _store.Query(status, operationFilter, requestedByFilter, since, pageIndex, pageSize);

    public List<ApprovalRequest> GetPending() => _store.GetByStatus(ApprovalStatus.Pending);
    public List<string> GetDistinctOperationNames() => _store.GetDistinctOperationNames();
    public List<string> GetDistinctRequestedBy() => _store.GetDistinctRequestedBy();
    public List<ApprovalRequest> GetAll() => _store.GetAll();

    public async Task<ApprovalRequest> ApproveAsync(string id, string approver, CancellationToken ct)
    {
        var ar = _store.GetById(id);
        if (ar == null) throw new InvalidOperationException("审批请求不存在");
        if (ar.Status != ApprovalStatus.Pending) throw new InvalidOperationException("状态不是待审批");

        var profile = _sessions.TryGetProfile(ar.DomainId)
            ?? _profiles.LoadAll().FirstOrDefault(p => p.Id == ar.DomainId);
        if (profile == null)
        {
            _store.UpdateStatus(id, ApprovalStatus.Failed, approver, "找不到对应的 DomainProfile");
            return _store.GetById(id)!;
        }

        var req = new OperationRequest(ar.DomainId, ar.OperationName, ar.TargetDn, ar.Parameters);
        var result = await _orchestrator.ExecuteAsync(profile, req, simulate: false, requireApproval: false, ct);

        var status = result.Success ? ApprovalStatus.Executed : ApprovalStatus.Failed;
        _store.UpdateStatus(id, status, approver, result.Message);
        return _store.GetById(id)!;
    }

    public void Reject(string id, string approver, string reason)
    {
        var ar = _store.GetById(id);
        if (ar == null) throw new InvalidOperationException("审批请求不存在");
        if (ar.Status != ApprovalStatus.Pending) throw new InvalidOperationException("状态不是待审批");

        _store.UpdateStatus(id, ApprovalStatus.Rejected, approver, reason);
    }
}