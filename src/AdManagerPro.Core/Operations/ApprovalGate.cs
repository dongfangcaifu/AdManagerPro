using System.Collections.Concurrent;

namespace AdManagerPro.Core.Operations;

public class ApprovalGate
{
    public bool RequireApproval { get; set; } = false;
    private readonly ConcurrentDictionary<string, bool> _approved = new();

    public bool IsApproved(string operationName) =>
        !RequireApproval || _approved.ContainsKey(operationName);

    public void Approve(string operationName) => _approved[operationName] = true;
    public void Reject(string operationName) => _approved.TryRemove(operationName, out _);
    public void Clear() => _approved.Clear();
}