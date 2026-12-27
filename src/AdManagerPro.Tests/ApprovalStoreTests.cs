using System;
using System.IO;
using AdManagerPro.Core.Operations;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AdManagerPro.Tests;

public class ApprovalStoreTests
{
    private static string NewTempDb() => Path.Combine(Path.GetTempPath(), $"approval_test_{Guid.NewGuid():N}.db");

    private static void Cleanup(string db)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(db)) File.Delete(db);
    }

    [Fact]
    public void Create_GetById_RoundTrip()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            var r = new ApprovalRequest
            {
                OperationName = "DisableUser",
                DomainId = "dom1",
                TargetDn = "CN=test,DC=example,DC=com",
                RequestedBy = "tester",
                Parameters = new() { ["Key1"] = "Val1" }
            };
            store.Create(r);

            var loaded = store.GetById(r.Id);
            Assert.NotNull(loaded);
            Assert.Equal("DisableUser", loaded!.OperationName);
            Assert.Equal("Val1", loaded.Parameters["Key1"]);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void UpdateStatus_ChangesStatus()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            var r = new ApprovalRequest { OperationName = "Op", DomainId = "dom", TargetDn = "CN=x" };
            store.Create(r);

            store.UpdateStatus(r.Id, ApprovalStatus.Executed, "admin", "成功");

            var loaded = store.GetById(r.Id);
            Assert.Equal(ApprovalStatus.Executed, loaded!.Status);
            Assert.Equal("admin", loaded.ApprovedBy);
            Assert.Equal("成功", loaded.ResultMessage);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void Query_FilterByStatus()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            store.Create(new ApprovalRequest { OperationName = "Op1", DomainId = "d", TargetDn = "t1" });
            store.Create(new ApprovalRequest { OperationName = "Op2", DomainId = "d", TargetDn = "t2", Status = ApprovalStatus.Executed });

            var pending = store.Query(ApprovalStatus.Pending, null, null, null, 0, 50);
            Assert.Equal(1, pending.TotalCount);
            Assert.Equal("Op1", pending.Items[0].OperationName);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void RequireApproval_RoundTrip()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            Assert.False(store.GetRequireApproval());
            store.SetRequireApproval(true);
            Assert.True(store.GetRequireApproval());
            store.SetRequireApproval(false);
            Assert.False(store.GetRequireApproval());
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void GetDistinctOperationNames_ReturnsUnique()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            store.Create(new ApprovalRequest { OperationName = "A", DomainId = "d", TargetDn = "t1" });
            store.Create(new ApprovalRequest { OperationName = "B", DomainId = "d", TargetDn = "t2" });
            store.Create(new ApprovalRequest { OperationName = "A", DomainId = "d", TargetDn = "t3" });

            var names = store.GetDistinctOperationNames();
            Assert.Equal(2, names.Count);
            Assert.Contains("A", names);
            Assert.Contains("B", names);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void FindPending_ReturnsPendingRequest_ForSameKey()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            var r = new ApprovalRequest
            {
                OperationName = "DisableUser",
                DomainId = "dom1",
                TargetDn = "CN=test,DC=example,DC=com"
            };
            store.Create(r);

            var found = store.FindPending("dom1", "DisableUser", "CN=test,DC=example,DC=com");

            Assert.NotNull(found);
            Assert.Equal(r.Id, found!.Id);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void FindPending_IgnoresNonPendingRequests()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            var r = new ApprovalRequest
            {
                OperationName = "DisableUser",
                DomainId = "dom1",
                TargetDn = "CN=test,DC=example,DC=com"
            };
            store.Create(r);
            store.UpdateStatus(r.Id, ApprovalStatus.Executed, "admin", "成功");

            Assert.Null(store.FindPending("dom1", "DisableUser", "CN=test,DC=example,DC=com"));
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public void FindPending_RequiresAllThreeKeyPartsToMatch()
    {
        var db = NewTempDb();
        try
        {
            var store = new ApprovalStore(db);
            store.Create(new ApprovalRequest
            {
                OperationName = "DisableUser",
                DomainId = "dom1",
                TargetDn = "CN=test,DC=example,DC=com"
            });

            Assert.Null(store.FindPending("dom2", "DisableUser", "CN=test,DC=example,DC=com"));
            Assert.Null(store.FindPending("dom1", "EnableUser", "CN=test,DC=example,DC=com"));
            Assert.Null(store.FindPending("dom1", "DisableUser", "CN=other,DC=example,DC=com"));
            Assert.NotNull(store.FindPending("dom1", "DisableUser", "CN=test,DC=example,DC=com"));
        }
        finally { Cleanup(db); }
    }
}
