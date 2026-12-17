// Operations/Bulk/BulkImportPreview.cs
namespace AdManagerPro.Core.Operations.Bulk;

public sealed record BulkImportRow(
    int RowNumber,
    string SamAccountName,
    string DisplayName,
    string TargetOu,
    string? InitialPassword,
    string? ConflictReason);

public sealed record BulkImportPreview(
    IReadOnlyList<BulkImportRow> ValidRows,
    IReadOnlyList<BulkImportRow> ConflictRows,
    IReadOnlyList<BulkImportRow> ErrorRows);