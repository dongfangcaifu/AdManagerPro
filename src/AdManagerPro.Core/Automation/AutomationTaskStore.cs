using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AdManagerPro.Core.Automation;

public sealed class AutomationTaskStore
{
    private readonly string _connStr;

    public AutomationTaskStore(string dbPath)
    {
        _connStr = $"Data Source={dbPath}";
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS automation_tasks(
              id TEXT PRIMARY KEY, json TEXT NOT NULL, enabled INTEGER NOT NULL);
            ";
        cmd.ExecuteNonQuery();
    }

    public void Save(AutomationTask t)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO automation_tasks(id,json,enabled) VALUES($id,$j,$e) " +
                          "ON CONFLICT(id) DO UPDATE SET json=$j,enabled=$e";
        cmd.Parameters.AddWithValue("$id", t.Id);
        cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(t));
        cmd.Parameters.AddWithValue("$e", t.Enabled ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public List<AutomationTask> LoadEnabled()
    {
        var list = new List<AutomationTask>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM automation_tasks WHERE enabled=1";
        using var r = cmd.ExecuteReader();
        while (r.Read()) 
            list.Add(JsonSerializer.Deserialize<AutomationTask>(r.GetString(0))!);
        return list;
    }

    public List<AutomationTask> LoadAll()
    {
        var list = new List<AutomationTask>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM automation_tasks";
        using var r = cmd.ExecuteReader();
        while (r.Read()) 
            list.Add(JsonSerializer.Deserialize<AutomationTask>(r.GetString(0))!);
        return list;
    }

    public void Delete(string id)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM automation_tasks WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
}