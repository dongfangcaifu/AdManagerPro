using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace AdManagerPro.Core.Audit;

public class AuditLogRecord
{
    public string Timestamp { get; set; } = "";
    public string Operator { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Target { get; set; } = "";
    public string Result { get; set; } = "";
    public string Dc { get; set; } = "";
    public bool Simulated { get; set; }
}

public sealed class AuditQueryResult
{
    public List<AuditLogRecord> Items { get; set; } = new();
    public int TotalCount { get; set; }
}

public class AuditLogStore
{
    private readonly string _connStr;

    public AuditLogStore(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

        _connStr = $"Data Source={dbPath}";
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS audit_logs(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              ts TEXT, operator TEXT, operation TEXT, target TEXT,
              result TEXT, dc TEXT, simulated INTEGER);

            CREATE INDEX IF NOT EXISTS idx_audit_ts ON audit_logs(ts);
            CREATE INDEX IF NOT EXISTS idx_audit_operation ON audit_logs(operation);
            CREATE INDEX IF NOT EXISTS idx_audit_operator ON audit_logs(operator);
            CREATE INDEX IF NOT EXISTS idx_audit_simulated ON audit_logs(simulated);
            ";
        cmd.ExecuteNonQuery();
    }

    public void Append(string op, string target, string result, string dc, bool simulated)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO audit_logs(ts,operator,operation,target,result,dc,simulated)
            VALUES($ts,$op,$on,$tg,$rs,$dc,$si);
            ";
        cmd.Parameters.AddWithValue("$ts", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$op", Environment.UserName);
        cmd.Parameters.AddWithValue("$on", op);
        cmd.Parameters.AddWithValue("$tg", target);
        cmd.Parameters.AddWithValue("$rs", result);
        cmd.Parameters.AddWithValue("$dc", dc ?? "");
        cmd.Parameters.AddWithValue("$si", simulated ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public List<AuditLogRecord> QueryRecent(int days = 30, int limit = 200)
    {
        var list = new List<AuditLogRecord>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            SELECT ts,operator,operation,target,result,dc,simulated
            FROM audit_logs
            WHERE ts >= $since
            ORDER BY id DESC LIMIT $lim;
            ";
        cmd.Parameters.AddWithValue("$since", DateTime.Now.AddDays(-days).ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    /// <summary>
    /// 多条件分页查询。操作、操作员、结果均为 LIKE 模糊匹配；since 为空表示不限时间。
    /// </summary>
    public AuditQueryResult Query(
        string? operationFilter = null,
        string? operatorFilter = null,
        string? resultFilter = null,
        DateTime? since = null,
        int pageIndex = 0,
        int pageSize = 50)
    {
        if (pageIndex < 0) pageIndex = 0;
        if (pageSize < 1) pageSize = 50;

        var where = new List<string>();
        var parameters = new List<(string Name, object Value)>();

        if (!string.IsNullOrWhiteSpace(operationFilter))
        {
            where.Add("operation LIKE $op");
            parameters.Add(("$op", $"%{operationFilter.Trim()}%"));
        }
        if (!string.IsNullOrWhiteSpace(operatorFilter))
        {
            where.Add("operator LIKE $by");
            parameters.Add(("$by", $"%{operatorFilter.Trim()}%"));
        }
        if (!string.IsNullOrWhiteSpace(resultFilter))
        {
            where.Add("result LIKE $rs");
            parameters.Add(("$rs", $"%{resultFilter.Trim()}%"));
        }
        if (since.HasValue)
        {
            where.Add("ts >= $since");
            parameters.Add(("$since", since.Value.ToString("yyyy-MM-dd HH:mm:ss")));
        }

        var whereClause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

        using var c = new SqliteConnection(_connStr); c.Open();

        int total;
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"SELECT COUNT(*) FROM audit_logs {whereClause}";
            foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
            total = Convert.ToInt32(cmd.ExecuteScalar());
        }

        var items = new List<AuditLogRecord>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $@"
                SELECT ts,operator,operation,target,result,dc,simulated
                FROM audit_logs {whereClause}
                ORDER BY id DESC
                LIMIT $limit OFFSET $offset;
                ";
            foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
            cmd.Parameters.AddWithValue("$limit", pageSize);
            cmd.Parameters.AddWithValue("$offset", pageIndex * pageSize);
            using var r = cmd.ExecuteReader();
            while (r.Read()) items.Add(Read(r));
        }

        return new AuditQueryResult { Items = items, TotalCount = total };
    }

    public int DeleteBefore(DateTime cutoff)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM audit_logs WHERE ts < $cutoff";
        cmd.Parameters.AddWithValue("$cutoff", cutoff.ToString("yyyy-MM-dd HH:mm:ss"));
        return cmd.ExecuteNonQuery();
    }

    private static AuditLogRecord Read(SqliteDataReader r)
    {
        return new AuditLogRecord
        {
            Timestamp = r.GetString(0),
            Operator = r.GetString(1),
            Operation = r.GetString(2),
            Target = r.GetString(3),
            Result = r.GetString(4),
            Dc = r.IsDBNull(5) ? "" : r.GetString(5),
            Simulated = r.GetInt32(6) == 1
        };
    }
}