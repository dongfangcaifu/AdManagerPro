using System;
using System.IO;
using AdManagerPro.Core.Audit;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AdManagerPro.Tests;

public class AuditLogStoreTests
{
    private static string NewTempDb() => Path.Combine(Path.GetTempPath(), $"audit_test_{Guid.NewGuid():N}.db");

    private static void Cleanup(string db)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(db)) File.Delete(db);
    }

    [Fact]
    public void Append_Query_ReturnsRecord()
    {
        var db = NewTempDb();
        try
        {
            var store = new AuditLogStore(db);
            store.Append("TestOp", "CN=target", "成功", "dc1.example.com", false);

            var result = store.Query();
            Assert.Equal(1, result.TotalCount);
            Assert.Single(result.Items);
            Assert.Equal("TestOp", result.Items[0].Operation);
            Assert.Equal("成功", result.Items[0].Result);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void Query_FilterByOperation()
    {
        var db = NewTempDb();
        try
        {
            var store = new AuditLogStore(db);
            store.Append("DisableUser", "CN=a", "成功", "dc1", false);
            store.Append("ResetPassword", "CN=b", "成功", "dc1", false);

            var result = store.Query(operationFilter: "Disable");
            Assert.Equal(1, result.TotalCount);
            Assert.Equal("DisableUser", result.Items[0].Operation);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void Query_Paging()
    {
        var db = NewTempDb();
        try
        {
            var store = new AuditLogStore(db);
            for (int i = 0; i < 5; i++)
                store.Append($"Op{i}", $"target{i}", "成功", "dc1", false);

            var page0 = store.Query(pageIndex: 0, pageSize: 2);
            Assert.Equal(5, page0.TotalCount);
            Assert.Equal(2, page0.Items.Count);

            var page2 = store.Query(pageIndex: 2, pageSize: 2);
            Assert.Single(page2.Items);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void Query_FilterBySimulatedResult()
    {
        var db = NewTempDb();
        try
        {
            var store = new AuditLogStore(db);
            store.Append("OpA", "t1", "演练模式拦截", "dc1", true);
            store.Append("OpB", "t2", "成功", "dc1", false);

            var result = store.Query(resultFilter: "演练");
            Assert.Equal(1, result.TotalCount);
            Assert.True(result.Items[0].Simulated);
        }
        finally { Cleanup(db); }
    }
}