using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AdManagerPro.Core.Audit;

public sealed class AuditMaintenanceService
{
    private readonly AuditLogStore _store;

    public AuditMaintenanceService(AuditLogStore store) => _store = store;

    /// <summary>
    /// 归档并清理：将 olderThanDays 之前的审计日志导出为 CSV，再从 SQLite 删除。
    /// 返回 (归档文件路径, 归档条数, 清理条数)。
    /// </summary>
    public (string ArchiveFile, int ArchivedCount, int DeletedCount) ArchiveAndCleanup(int olderThanDays, string? archiveDir = null)
    {
        if (olderThanDays < 1)
            throw new ArgumentOutOfRangeException(nameof(olderThanDays), "至少保留 1 天");

        var cutoff = DateTime.Now.AddDays(-olderThanDays);
        var queryResult = _store.Query(null, null, null, null, 0, int.MaxValue);

        var oldRecords = new List<AuditLogRecord>();
        foreach (var r in queryResult.Items)
        {
            if (DateTime.TryParse(r.Timestamp, out var dt) && dt < cutoff)
                oldRecords.Add(r);
        }

        if (oldRecords.Count == 0)
            return ("", 0, 0);

        var dir = archiveDir ?? Path.Combine(AppContext.BaseDirectory, "AuditArchives");
        Directory.CreateDirectory(dir);
        var filePath = Path.Combine(dir, $"audit_archive_before_{cutoff:yyyyMMdd}.csv");

        using (var sw = new StreamWriter(filePath, false, Encoding.UTF8))
        {
            sw.WriteLine("时间,操作员,操作,目标,结果,DC,演练");
            foreach (var r in oldRecords)
                sw.WriteLine(string.Join(",", new[]
                {
                    EscapeCsv(r.Timestamp), EscapeCsv(r.Operator), EscapeCsv(r.Operation),
                    EscapeCsv(r.Target), EscapeCsv(r.Result), EscapeCsv(r.Dc),
                    r.Simulated ? "是" : "否"
                }));
        }

        var deleted = _store.DeleteBefore(cutoff);
        return (filePath, oldRecords.Count, deleted);
    }

    private static string EscapeCsv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}