using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AdManagerPro.Core.Configuration;

public sealed class ProfileStore
{
    private readonly string _connStr;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AdManagerPro.v1");

    public ProfileStore(string dbPath)
    {
        _connStr = $"Data Source={dbPath}";
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS profiles(id TEXT PRIMARY KEY, json TEXT NOT NULL);";
        cmd.ExecuteNonQuery();
    }

    public void Save(DomainProfile p)
    {
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO profiles(id,json) VALUES($id,$json) ON CONFLICT(id) DO UPDATE SET json=$json";
        cmd.Parameters.AddWithValue("$id", p.Id);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(p));
        cmd.ExecuteNonQuery();
    }

    public List<DomainProfile> LoadAll()
    {
        var list = new List<DomainProfile>();
        using var c = new SqliteConnection(_connStr); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM profiles";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(JsonSerializer.Deserialize<DomainProfile>(r.GetString(0))!);
        return list;
    }

    public static string Protect(string plain) =>
        Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    public static string Unprotect(string cipher) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(
            Convert.FromBase64String(cipher), Entropy, DataProtectionScope.CurrentUser));
}