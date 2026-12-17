using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;
using ClosedXML.Excel;

namespace AdManagerPro.Core.Operations.Bulk;

public sealed class ExcelUserImporter
{
    private readonly DomainSessionManager _sessions;
    public ExcelUserImporter(DomainSessionManager sessions) => _sessions = sessions;

    public async Task<BulkImportPreview> PreviewAsync(DomainProfile profile, string excelPath, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        using var wb = new XLWorkbook(excelPath);
        var ws = wb.Worksheet(1);

        var valid = new List<BulkImportRow>();
        var conflicts = new List<BulkImportRow>();
        var errors = new List<BulkImportRow>();

        foreach (var row in ws.RowsUsed().Skip(1))
        {
            var sam = row.Cell(1).GetString().Trim();
            var display = row.Cell(2).GetString().Trim();
            var ou = row.Cell(3).GetString().Trim();
            var pwd = row.Cell(4).GetString();

            if (string.IsNullOrWhiteSpace(sam) || string.IsNullOrWhiteSpace(ou))
            {
                errors.Add(new BulkImportRow(row.RowNumber(), sam, display, ou, pwd, "SAM 或目标 OU 为空"));
                continue;
            }

            var exists = await session.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(profile.EffectiveBaseDn, $"(sAMAccountName={Escape(sam)})", SearchScope.Subtree, "distinguishedName");
                var resp = (SearchResponse)conn.SendRequest(req);
                return resp.Entries.Count > 0;
            }, ct);

            if (exists)
            {
                var suggested = sam + "_" + DateTime.Now.ToString("yyyyMMdd");
                conflicts.Add(new BulkImportRow(row.RowNumber(), sam, display, ou, pwd, $"sAMAccountName 已存在，建议改为 {suggested}"));
            }
            else
            {
                valid.Add(new BulkImportRow(row.RowNumber(), sam, display, ou, pwd, null));
            }
        }
        return new BulkImportPreview(valid, conflicts, errors);
    }

    private static string Escape(string s) => s.Replace("\\", "\\5c").Replace("(", "\\28").Replace(")", "\\29").Replace("*", "\\2a");
}