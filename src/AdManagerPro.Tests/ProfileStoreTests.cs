using System;
using System.IO;
using AdManagerPro.Core.Configuration;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AdManagerPro.Tests;

public class ProfileStoreTests
{
    private static string NewTempDb() => Path.Combine(Path.GetTempPath(), $"profile_test_{Guid.NewGuid():N}.db");

    private static void Cleanup(string db)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(db)) File.Delete(db);
    }

    [Fact]
    public void Protect_Unprotect_RoundTrip()
    {
        var plain = "P@ssw0rd!测试";
        var cipher = ProfileStore.Protect(plain);
        Assert.NotEqual(plain, cipher);
        Assert.Equal(plain, ProfileStore.Unprotect(cipher));
    }

    [Fact]
    public void Save_LoadAll_RoundTrip()
    {
        var db = NewTempDb();
        try
        {
            var store = new ProfileStore(db);
            var p = new DomainProfile
            {
                Id = "test-id-1",
                DomainDns = "example.com",
                Username = "admin",
                UseLdaps = true,
                EncryptedPassword = ProfileStore.Protect("secret")
            };
            store.Save(p);

            var loaded = store.LoadAll();
            Assert.Single(loaded);
            Assert.Equal("test-id-1", loaded[0].Id);
            Assert.Equal("example.com", loaded[0].DomainDns);
            Assert.Equal("admin", loaded[0].Username);
            Assert.True(loaded[0].UseLdaps);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void Save_UpdateExisting_Overwrites()
    {
        var db = NewTempDb();
        try
        {
            var store = new ProfileStore(db);
            var p = new DomainProfile { Id = "id-1", DomainDns = "a.com", Username = "u1" };
            store.Save(p);
            p.DomainDns = "b.com";
            store.Save(p);

            var loaded = store.LoadAll();
            Assert.Single(loaded);
            Assert.Equal("b.com", loaded[0].DomainDns);
        }
        finally { Cleanup(db); }
    }
}