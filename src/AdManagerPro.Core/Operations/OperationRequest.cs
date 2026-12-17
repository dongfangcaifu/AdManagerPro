using System.Collections.Generic;

namespace AdManagerPro.Core.Operations;

public sealed record OperationRequest(
    string DomainProfileId,
    string OperationName,
    string TargetDn,
    Dictionary<string, string> Parameters);