using System;
using System.Collections.Generic;

namespace AdManagerPro.Core.Operations;

public enum ApprovalStatus
{
    Pending,
    Approved,
    Rejected,
    Executed,
    Failed
}

public class ApprovalRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string OperationName { get; set; } = "";
    public string DomainId { get; set; } = "";
    public string TargetDn { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = new();
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;
    public string RequestedBy { get; set; } = Environment.UserName;
    public DateTime RequestedAt { get; set; } = DateTime.Now;
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ResultMessage { get; set; }
    public bool Simulate { get; set; }
}