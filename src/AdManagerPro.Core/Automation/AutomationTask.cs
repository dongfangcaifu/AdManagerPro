using System;
using System.Collections.Generic;

namespace AdManagerPro.Core.Automation;

public enum ApprovalPolicy { None, Optional, Required }

public sealed class AutomationTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string DomainProfileId { get; set; } = "";
    public string OperationName { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = new();
    public string CronExpression { get; set; } = "0 0 2 * * ?";
    public ApprovalPolicy ApprovalPolicy { get; set; } = ApprovalPolicy.Optional;
    public bool Simulate { get; set; }
    public bool Enabled { get; set; } = true;

    // 邮件与报表扩展字段
    public string? MailProfileId { get; set; }
    public string? MailTo { get; set; }
    public string? MailCc { get; set; }
    public string? ReportName { get; set; }
}