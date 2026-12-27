using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace AdManagerPro.Core.Audit;

public static class DbBackupService
{
    /// <summary>
    /// 用 SQLite 的 VACUUM INTO 语法做在线备份（不阻塞现有连接）。
    /// </summary>
    public static string Backup(string dbPath, string? destinationPath = null)
    {
        if (!File.Exists(dbPath))
            throw new InvalidOperationException($"数据库文件不存在: {dbPath}");

        var dest = destinationPath ?? Path.Combine(
            Path.GetDirectoryName(dbPath) ?? ".",
            $"admanager_backup_{DateTime.Now:yyyyMMdd_HHmmss}.db");

        var destDir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
            Directory.CreateDirectory(destDir);

        if (File.Exists(dest)) File.Delete(dest);

        using var c = new SqliteConnection($"Data Source={dbPath}");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "VACUUM INTO $dest";
        cmd.Parameters.AddWithValue("$dest", dest);
        cmd.ExecuteNonQuery();

        return dest;
    }
}