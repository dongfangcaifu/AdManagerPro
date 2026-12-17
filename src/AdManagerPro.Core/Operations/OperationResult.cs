namespace AdManagerPro.Core.Operations;

public sealed record OperationResult(
    bool Success,
    bool Simulated,
    string Message,
    string? ActualDc)
{
    public static OperationResult Ok(string message, string? actualDc = null) =>
        new(true, false, message, actualDc);

    public static OperationResult Fail(string message) =>
        new(false, false, message, null);

    public static OperationResult DryRun(string message) =>
        new(true, true, message, null);
}