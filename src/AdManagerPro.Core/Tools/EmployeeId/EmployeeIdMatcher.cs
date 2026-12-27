using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Operations;
using ClosedXML.Excel;

namespace AdManagerPro.Core.Tools.EmployeeId;

public sealed record MatchRow(int RowNumber, string Name, string EmployeeId, string? MatchedDn, string MatchKind, string? Note);
public enum MatchKind { Exact, Fuzzy, Ambiguous, NotFound }

public sealed class EmployeeIdMatcher
{
    private readonly DomainSessionManager _sessions;
    private readonly OperationOrchestrator _orchestrator;
    private readonly string _attributeName;

    public EmployeeIdMatcher(DomainSessionManager sessions, OperationOrchestrator orchestrator, string attributeName = "employeeID")
    {
        _sessions = sessions;
        _orchestrator = orchestrator;
        _attributeName = attributeName;
    }

    public async Task<List<MatchRow>> MatchAsync(DomainProfile profile, string excelPath, CancellationToken ct)
    {
        var session = _sessions.GetOrCreate(profile);
        using var wb = new XLWorkbook(excelPath);
        var ws = wb.Worksheet(1);

        var rows = new List<MatchRow>();
        foreach (var row in ws.RowsUsed().Skip(1))
        {
            var name = row.Cell(1).GetString().Trim();
            var empId = row.Cell(2).GetString().Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(empId))
            {
                rows.Add(new MatchRow(row.RowNumber(), name, empId, null, "Skipped", "姓名或工号为空"));
                continue;
            }
            var result = await FindUserAsync(session, name, ct);
            rows.Add(new MatchRow(row.RowNumber(), name, empId, result.Dn, result.Kind.ToString(), result.Note));
        }
        return rows;
    }

    public async Task<OperationResult> WriteBackAsync(DomainProfile profile, IEnumerable<MatchRow> toWrite, CancellationToken ct)
    {
        var success = 0;
        var failed = new List<string>();

        foreach (var row in toWrite.Where(r => r.MatchedDn != null))
        {
            try
            {
                var req = new OperationRequest(
                    profile.Id,
                    "UpdateUserAttributes",
                    row.MatchedDn!,
                    new() { ["Attr.employeeID"] = row.EmployeeId });

                var res = await _orchestrator.ExecuteAsync(profile, req, ct);
                if (res.Success && !res.Simulated) success++;
                else if (!res.Simulated) failed.Add($"{row.Name}: {res.Message}");
            }
            catch (Exception ex)
            {
                failed.Add($"{row.Name}: {ex.Message}");
            }
        }

        return new OperationResult(
            failed.Count == 0,
            false,
            $"成功 {success} 条，失败 {failed.Count} 条",
            null);
    }

    private static async Task<(string? Dn, MatchKind Kind, string? Note)> FindUserAsync(DomainSession session, string name, CancellationToken ct)
    {
        var filters = new[] { ("displayName", name, MatchKind.Exact), ("cn", name, MatchKind.Exact), ("name", name, MatchKind.Exact), ("displayName", $"*{name}*", MatchKind.Fuzzy) };
        foreach (var (attr, value, kind) in filters)
        {
            var esc = Escape(value);
            var dn = await session.ExecuteAsync(conn =>
            {
                var req = new SearchRequest(session.Profile.EffectiveBaseDn, $"(&(objectClass=user)({attr}={esc}))", SearchScope.Subtree, "distinguishedName");
                req.Controls.Add(new PageResultRequestControl(2));
                var resp = (SearchResponse)conn.SendRequest(req);
                return resp.Entries.Count switch { 0 => null, 1 => resp.Entries[0].DistinguishedName, _ => "__AMBIGUOUS__" };
            }, ct);

            if (dn == "__AMBIGUOUS__") return (null, MatchKind.Ambiguous, $"{attr} 匹配到多个用户，需人工确认");
            if (dn != null) return (dn, kind, null);
        }
        return (null, MatchKind.NotFound, "未找到匹配用户");
    }

    private static string Escape(string s) => s.Replace("\\", "\\5c").Replace("(", "\\28").Replace(")", "\\29").Replace("*", "\\2a");
}