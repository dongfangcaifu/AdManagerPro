using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AdManagerPro.Core.Operations;

public sealed class ApprovalQueryResult
{
    public List<ApprovalRequest> Items { get; set; } = new();
    public int TotalCount { get; set; }
}

public sealed class ApprovalStore
{
    private readonly string _connStr;

    public ApprovalStore(string dbPath)
    {
        _connStr = $"Data Source={dbPath}";
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS approval_requests(
                id TEXT PRIMARY KEY,
                operation_name TEXT NOT NULL,
                domain_id TEXT NOT NULL,
                target_dn TEXT NOT NULL,
                parameters_json TEXT NOT NULL,
                status INTEGER NOT NULL,
                requested_by TEXT NOT NULL,
                requested_at TEXT NOT NULL,
                approved_by TEXT,
                approved_at TEXT,
                result_message TEXT,
                simulated INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS approval_settings(
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
        ";
        cmd.ExecuteNonQuery();
    }

    public void Create(ApprovalRequest r)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO approval_requests
            (id, operation_name, domain_id, target_dn, parameters_json, status,
             requested_by, requested_at, approved_by, approved_at, result_message, simulated)
            VALUES ($id, $op, $dom, $dn, $pj, $st, $rb, $ra, $ab, $aa, $rm, $si);
        ";
        cmd.Parameters.AddWithValue("$id", r.Id);
        cmd.Parameters.AddWithValue("$op", r.OperationName);
        cmd.Parameters.AddWithValue("$dom", r.DomainId);
        cmd.Parameters.AddWithValue("$dn", r.TargetDn);
        cmd.Parameters.AddWithValue("$pj", JsonSerializer.Serialize(r.Parameters));
        cmd.Parameters.AddWithValue("$st", (int)r.Status);
        cmd.Parameters.AddWithValue("$rb", r.RequestedBy);
        cmd.Parameters.AddWithValue("$ra", r.RequestedAt.ToString("o"));
        cmd.Parameters.AddWithValue("$ab", (object?)r.ApprovedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$aa", r.ApprovedAt.HasValue ? r.ApprovedAt.Value.ToString("o") : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$rm", (object?)r.ResultMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$si", r.Simulate ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public List<ApprovalRequest> GetByStatus(ApprovalStatus status)
    {
        var list = new List<ApprovalRequest>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM approval_requests WHERE status = $st ORDER BY requested_at DESC";
        cmd.Parameters.AddWithValue("$st", (int)status);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    public List<ApprovalRequest> GetAll(DateTime? since = null)
    {
        var list = new List<ApprovalRequest>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        if (since.HasValue)
        {
            cmd.CommandText = "SELECT * FROM approval_requests WHERE requested_at >= $since ORDER BY requested_at DESC";
            cmd.Parameters.AddWithValue("$since", since.Value.ToString("o"));
        }
        else
        {
            cmd.CommandText = "SELECT * FROM approval_requests ORDER BY requested_at DESC";
        }
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    public ApprovalRequest? GetById(string id)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM approval_requests WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public void UpdateStatus(string id, ApprovalStatus status, string? approvedBy, string? resultMessage)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            UPDATE approval_requests
            SET status = $st, approved_by = $ab, approved_at = $aa, result_message = $rm
            WHERE id = $id;
        ";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$st", (int)status);
        cmd.Parameters.AddWithValue("$ab", (object?)approvedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$aa", approvedBy != null ? DateTime.Now.ToString("o") : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$rm", (object?)resultMessage ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public ApprovalQueryResult Query(
        ApprovalStatus? status,
        string? operationFilter,
        string? requestedByFilter,
        DateTime? since,
        int pageIndex,
        int pageSize)
    {
        if (pageIndex < 0) pageIndex = 0;
        if (pageSize < 1) pageSize = 50;

        var where = new List<string>();
        var parameters = new List<(string Name, object Value)>();

        if (status.HasValue)
        {
            where.Add("status = $st");
            parameters.Add(("$st", (int)status.Value));
        }
        if (!string.IsNullOrEmpty(operationFilter))
        {
            where.Add("operation_name = $op");
            parameters.Add(("$op", operationFilter));
        }
        if (!string.IsNullOrEmpty(requestedByFilter))
        {
            where.Add("requested_by = $rb");
            parameters.Add(("$rb", requestedByFilter));
        }
        if (since.HasValue)
        {
            where.Add("requested_at >= $since");
            parameters.Add(("$since", since.Value.ToString("o")));
        }

        var whereClause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

        using var c = new SqliteConnection(_connStr); c.Open();

        int total;
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"SELECT COUNT(*) FROM approval_requests {whereClause}";
            foreach (var (n, v) in parameters) cmd.Parameters.AddWithValue(n, v);
            total = Convert.ToInt32(cmd.ExecuteScalar());
        }

        var items = new List<ApprovalRequest>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"SELECT * FROM approval_requests {whereClause} ORDER BY requested_at DESC LIMIT $limit OFFSET $offset";
            foreach (var (n, v) in parameters) cmd.Parameters.AddWithValue(n, v);
            cmd.Parameters.AddWithValue("$limit", pageSize);
            cmd.Parameters.AddWithValue("$offset", pageIndex * pageSize);
            using var r = cmd.ExecuteReader();
            while (r.Read()) items.Add(Read(r));
        }

        return new ApprovalQueryResult { Items = items, TotalCount = total };
    }

    /// <summary>
    /// 查找同一 (域, 操作, 目标) 上仍处于 Pending 的审批单。
    /// 自动化任务每个调度周期都会再次提交，这里用于去重，避免每轮都新开一张单。
    /// </summary>
    public ApprovalRequest? FindPending(string domainId, string operationName, string targetDn)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            SELECT * FROM approval_requests
            WHERE status = $st AND domain_id = $dom AND operation_name = $op AND target_dn = $dn
            ORDER BY requested_at DESC
            LIMIT 1;
        ";
        cmd.Parameters.AddWithValue("$st", (int)ApprovalStatus.Pending);
        cmd.Parameters.AddWithValue("$dom", domainId ?? "");
        cmd.Parameters.AddWithValue("$op", operationName ?? "");
        cmd.Parameters.AddWithValue("$dn", targetDn ?? "");
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public bool GetRequireApproval()
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM approval_settings WHERE key = 'RequireApproval'";
        var val = cmd.ExecuteScalar()?.ToString();
        return val == "1";
    }

    public void SetRequireApproval(bool value)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO approval_settings(key,value) VALUES('RequireApproval',$v) ON CONFLICT(key) DO UPDATE SET value=$v";
        cmd.Parameters.AddWithValue("$v", value ? "1" : "0");
        cmd.ExecuteNonQuery();
    }

    public List<string> GetDistinctOperationNames()
    {
        var list = new List<string>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT operation_name FROM approval_requests ORDER BY operation_name";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public List<string> GetDistinctRequestedBy()
    {
        var list = new List<string>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT requested_by FROM approval_requests ORDER BY requested_by";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static ApprovalRequest Read(SqliteDataReader r)
    {
        return new ApprovalRequest
        {
            Id = r.GetString(0),
            OperationName = r.GetString(1),
            DomainId = r.GetString(2),
            TargetDn = r.GetString(3),
            Parameters = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(4)) ?? new(),
            Status = (ApprovalStatus)r.GetInt32(5),
            RequestedBy = r.GetString(6),
            RequestedAt = DateTime.Parse(r.GetString(7)),
            ApprovedBy = r.IsDBNull(8) ? null : r.GetString(8),
            ApprovedAt = r.IsDBNull(9) ? null : DateTime.Parse(r.GetString(9)),
            ResultMessage = r.IsDBNull(10) ? null : r.GetString(10),
            Simulate = r.GetInt32(11) == 1
        };
    }
}