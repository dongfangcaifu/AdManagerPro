using System.Text.Json;
using Microsoft.Data.Sqlite;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Core.Audit;

public sealed class AuditStore
{
    private readonly string _connStr;
    public AuditStore(string dbPath)
    {
        _connStr = $"Data Source={dbPath}";
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS audit(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              ts TEXT, operator TEXT, domain TEXT, operation TEXT,
              target TEXT, params TEXT, success INTEGER, simulated INTEGER,
              message TEXT, dc TEXT);
            """;
        cmd.ExecuteNonQuery();
    }

    public void Write(string op, OperationRequest req, OperationResult res,
        string? dc, bool simulated)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO audit(ts,operator,domain,operation,target,params,success,simulated,message,dc)
            VALUES($ts,$op,$dm,$on,$tg,$pm,$su,$si,$ms,$dc)
            """;
        cmd.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$op", op);
        cmd.Parameters.AddWithValue("$dm", req.DomainProfileId);
        cmd.Parameters.AddWithValue("$on", req.OperationName);
        cmd.Parameters.AddWithValue("$tg", req.TargetDn);
        cmd.Parameters.AddWithValue("$pm", JsonSerializer.Serialize(req.Parameters));
        cmd.Parameters.AddWithValue("$su", res.Success ? 1 : 0);
        cmd.Parameters.AddWithValue("$si", simulated ? 1 : 0);
        cmd.Parameters.AddWithValue("$ms", res.Message);
        cmd.Parameters.AddWithValue("$dc", dc ?? "");
        cmd.ExecuteNonQuery();
    }
}