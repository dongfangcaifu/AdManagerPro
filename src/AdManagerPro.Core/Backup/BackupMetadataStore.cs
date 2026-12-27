using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AdManagerPro.Core.Backup;

public class BackupMetadataStore
{
    private readonly string _dbPath;

    public BackupMetadataStore(string dbPath)
    {
        _dbPath = dbPath;
        EnsureSchema();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath}");
        conn.Open();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS BackupMetadata (
    Id TEXT PRIMARY KEY,
    FileName TEXT,
    FilePath TEXT,
    CreatedAtUtc TEXT,
    ScanStartUtc TEXT,
    TargetOu TEXT,
    BackupType TEXT,
    ParentBackupId TEXT NULL,
    ObjectCount INTEGER,
    DeletedCount INTEGER,
    LastWhenChanged TEXT,
    Status TEXT,
    ErrorMessage TEXT,
    Operator TEXT,
    Simulated INTEGER
);
CREATE TABLE IF NOT EXISTS BackupRestoreHistory (
    Id TEXT PRIMARY KEY,
    BackupId TEXT,
    RestoredAtUtc TEXT,
    TargetOu TEXT,
    ConflictPolicy TEXT,
    SuccessCount INTEGER,
    FailCount INTEGER,
    SkippedCount INTEGER,
    Simulated INTEGER,
    Status TEXT,
    Detail TEXT
);";
        cmd.ExecuteNonQuery();
    }

    public void Insert(BackupMetadata m)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT OR REPLACE INTO BackupMetadata
(Id, FileName, FilePath, CreatedAtUtc, ScanStartUtc, TargetOu, BackupType, ParentBackupId,
 ObjectCount, DeletedCount, LastWhenChanged, Status, ErrorMessage, Operator, Simulated)
VALUES
($Id, $FileName, $FilePath, $CreatedAtUtc, $ScanStartUtc, $TargetOu, $BackupType, $ParentBackupId,
 $ObjectCount, $DeletedCount, $LastWhenChanged, $Status, $ErrorMessage, $Operator, $Simulated);";
        cmd.Parameters.AddWithValue("$Id", m.Id);
        cmd.Parameters.AddWithValue("$FileName", m.FileName);
        cmd.Parameters.AddWithValue("$FilePath", m.FilePath);
        cmd.Parameters.AddWithValue("$CreatedAtUtc", m.CreatedAtUtc);
        cmd.Parameters.AddWithValue("$ScanStartUtc", m.ScanStartUtc);
        cmd.Parameters.AddWithValue("$TargetOu", m.TargetOu);
        cmd.Parameters.AddWithValue("$BackupType", m.BackupType);
        cmd.Parameters.AddWithValue("$ParentBackupId", (object?)m.ParentBackupId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ObjectCount", m.ObjectCount);
        cmd.Parameters.AddWithValue("$DeletedCount", m.DeletedCount);
        cmd.Parameters.AddWithValue("$LastWhenChanged", m.LastWhenChanged);
        cmd.Parameters.AddWithValue("$Status", m.Status);
        cmd.Parameters.AddWithValue("$ErrorMessage", m.ErrorMessage);
        cmd.Parameters.AddWithValue("$Operator", m.Operator);
        cmd.Parameters.AddWithValue("$Simulated", m.Simulated ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public List<BackupMetadata> GetAll()
    {
        var list = new List<BackupMetadata>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM BackupMetadata ORDER BY CreatedAtUtc DESC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadMetadata(reader));
        return list;
    }

    public BackupMetadata? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM BackupMetadata WHERE Id = $Id LIMIT 1";
        cmd.Parameters.AddWithValue("$Id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadMetadata(reader) : null;
    }

    public BackupMetadata? GetLatestSuccessfulBackup()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM BackupMetadata WHERE Status = 'Success' ORDER BY CreatedAtUtc DESC LIMIT 1";
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadMetadata(reader) : null;
    }

    private static BackupMetadata ReadMetadata(SqliteDataReader r)
    {
        return new BackupMetadata
        {
            Id = r["Id"].ToString() ?? "",
            FileName = r["FileName"].ToString() ?? "",
            FilePath = r["FilePath"].ToString() ?? "",
            CreatedAtUtc = r["CreatedAtUtc"].ToString() ?? "",
            ScanStartUtc = r["ScanStartUtc"].ToString() ?? "",
            TargetOu = r["TargetOu"].ToString() ?? "",
            BackupType = r["BackupType"].ToString() ?? "Full",
            ParentBackupId = r["ParentBackupId"] == DBNull.Value ? null : r["ParentBackupId"].ToString(),
            ObjectCount = Convert.ToInt32(r["ObjectCount"]),
            DeletedCount = Convert.ToInt32(r["DeletedCount"]),
            LastWhenChanged = r["LastWhenChanged"].ToString() ?? "",
            Status = r["Status"].ToString() ?? "",
            ErrorMessage = r["ErrorMessage"].ToString() ?? "",
            Operator = r["Operator"].ToString() ?? "",
            Simulated = Convert.ToInt32(r["Simulated"]) != 0
        };
    }

    public void InsertRestoreHistory(BackupRestoreRecord record)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT OR REPLACE INTO BackupRestoreHistory
(Id, BackupId, RestoredAtUtc, TargetOu, ConflictPolicy, SuccessCount, FailCount, SkippedCount,
 Simulated, Status, Detail)
VALUES
($Id, $BackupId, $RestoredAtUtc, $TargetOu, $ConflictPolicy, $SuccessCount, $FailCount, $SkippedCount,
 $Simulated, $Status, $Detail);";
        cmd.Parameters.AddWithValue("$Id", record.Id);
        cmd.Parameters.AddWithValue("$BackupId", record.BackupId);
        cmd.Parameters.AddWithValue("$RestoredAtUtc", record.RestoredAtUtc);
        cmd.Parameters.AddWithValue("$TargetOu", record.TargetOu);
        cmd.Parameters.AddWithValue("$ConflictPolicy", record.ConflictPolicy);
        cmd.Parameters.AddWithValue("$SuccessCount", record.SuccessCount);
        cmd.Parameters.AddWithValue("$FailCount", record.FailCount);
        cmd.Parameters.AddWithValue("$SkippedCount", record.SkippedCount);
        cmd.Parameters.AddWithValue("$Simulated", record.Simulated ? 1 : 0);
        cmd.Parameters.AddWithValue("$Status", record.Status);
        cmd.Parameters.AddWithValue("$Detail", record.Detail);
        cmd.ExecuteNonQuery();
    }

    public List<BackupRestoreRecord> GetRestoreHistory(int limit)
    {
        var list = new List<BackupRestoreRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM BackupRestoreHistory ORDER BY RestoredAtUtc DESC LIMIT {Math.Max(1, limit)}";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new BackupRestoreRecord
            {
                Id = reader["Id"].ToString() ?? "",
                BackupId = reader["BackupId"].ToString() ?? "",
                RestoredAtUtc = reader["RestoredAtUtc"].ToString() ?? "",
                TargetOu = reader["TargetOu"].ToString() ?? "",
                ConflictPolicy = reader["ConflictPolicy"].ToString() ?? "",
                SuccessCount = Convert.ToInt32(reader["SuccessCount"]),
                FailCount = Convert.ToInt32(reader["FailCount"]),
                SkippedCount = Convert.ToInt32(reader["SkippedCount"]),
                Simulated = Convert.ToInt32(reader["Simulated"]) != 0,
                Status = reader["Status"].ToString() ?? "",
                Detail = reader["Detail"].ToString() ?? ""
            });
        }
        return list;
    }

    public BackupDashboardStats GetDashboardStats()
    {
        var stats = new BackupDashboardStats();
        using var conn = Open();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT CreatedAtUtc, ObjectCount, Status FROM BackupMetadata WHERE Status='Success' ORDER BY CreatedAtUtc DESC LIMIT 1";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                stats.LastBackupUtc = ParseUtc(reader["CreatedAtUtc"].ToString());
                stats.LastObjectCount = Convert.ToInt32(reader["ObjectCount"]);
                stats.LastStatus = reader["Status"].ToString() ?? "";
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM BackupMetadata WHERE Status='Failed'";
            stats.FailedCount = Convert.ToInt32(cmd.ExecuteScalar());
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*), MAX(RestoredAtUtc) FROM BackupRestoreHistory";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                stats.RestoreCount = Convert.ToInt32(reader[0]);
                stats.LastRestoreUtc = reader[1] == DBNull.Value ? null : ParseUtc(reader[1].ToString());
            }
        }

        return stats;
    }

    private static DateTime? ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
            return dt.ToUniversalTime();
        return null;
    }
}