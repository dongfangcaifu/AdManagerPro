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
        while (r.Read())
        {
            list.Add(new AuditLogRecord
            {
                Timestamp = r.GetString(0),
                Operator = r.GetString(1),
                Operation = r.GetString(2),
                Target = r.GetString(3),
                Result = r.GetString(4),
                Dc = r.GetString(5),
                Simulated = r.GetInt32(6) == 1
            });
        }
        return list;
    }
}