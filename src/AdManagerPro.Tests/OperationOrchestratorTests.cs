using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.DirectoryServices.Protocols;
using AdManagerPro.Core.Audit;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;
using AdManagerPro.Core.Operations;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AdManagerPro.Tests;

public class OperationOrchestratorTests
{
    private sealed class FakeOperation : IAdOperation
    {
        public string Name { get; }
        public int CallCount { get; private set; }
        public FakeOperation(string name) => Name = name;

        public Task<OperationResult> ExecuteAsync(
            LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct)
        {
            CallCount++;
            return Task.FromResult(OperationResult.Ok("fake executed"));
        }
    }

    private static DomainProfile MakeProfile() => new()
    {
        Id = "test-profile",
        DomainDns = "example.com",
        Username = "admin"
    };

    private static void Cleanup(string db)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(db)) File.Delete(db);
    }

    [Fact]
    public async Task Execute_UnknownOperation_ReturnsFail()
    {
        var db = Path.Combine(Path.GetTempPath(), $"orch_{Guid.NewGuid():N}.db");
        try
        {
            var audit = new AuditLogStore(db);
            var approvalStore = new ApprovalStore(db);
            using var sessions = new DomainSessionManager();
            var orch = new OperationOrchestrator(sessions, Array.Empty<IAdOperation>(), audit, approvalStore);

            var result = await orch.ExecuteAsync(MakeProfile(), new OperationRequest("p", "UnknownOp", "t", new()), default);

            Assert.False(result.Success);
            Assert.Contains("未知操作", result.Message);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public async Task Execute_Simulate_ReturnsDryRun()
    {
        var db = Path.Combine(Path.GetTempPath(), $"orch_{Guid.NewGuid():N}.db");
        try
        {
            var audit = new AuditLogStore(db);
            var approvalStore = new ApprovalStore(db);
            using var sessions = new DomainSessionManager();
            var fake = new FakeOperation("TestOp");
            var orch = new OperationOrchestrator(sessions, new[] { fake }, audit, approvalStore);
            orch.Simulate = true;

            var result = await orch.ExecuteAsync(MakeProfile(), new OperationRequest("p", "TestOp", "t", new()), default);

            Assert.True(result.Success);
            Assert.True(result.Simulated);
            Assert.Equal(0, fake.CallCount);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public async Task Execute_RequireApproval_RejectsUnapproved()
    {
        var db = Path.Combine(Path.GetTempPath(), $"orch_{Guid.NewGuid():N}.db");
        try
        {
            var audit = new AuditLogStore(db);
            var approvalStore = new ApprovalStore(db);
            using var sessions = new DomainSessionManager();
            var fake = new FakeOperation("TestOp");
            var orch = new OperationOrchestrator(sessions, new[] { fake }, audit, approvalStore);
            orch.Simulate = false;
            orch.RequireApproval = true;

            var result = await orch.ExecuteAsync(MakeProfile(), new OperationRequest("p", "TestOp", "t", new()), default);

            Assert.False(result.Success);
            Assert.Contains("审批", result.Message);
        }
        finally { Cleanup(db); }
    }

    [Fact]
    public async Task Execute_RequireApproval_CreatesPendingOnce_ThenReusesIt()
    {
        var db = Path.Combine(Path.GetTempPath(), $"orch_{Guid.NewGuid():N}.db");
        try
        {
            var audit = new AuditLogStore(db);
            var approvalStore = new ApprovalStore(db);
            using var sessions = new DomainSessionManager();
            var fake = new FakeOperation("TestOp");
            var orch = new OperationOrchestrator(sessions, new[] { fake }, audit, approvalStore);
            orch.Simulate = false;
            orch.RequireApproval = true;

            var profile = MakeProfile();
            var req = new OperationRequest(profile.Id, "TestOp", "CN=t,DC=example,DC=com", new());

            var first = await orch.ExecuteAsync(profile, req, default);
            var second = await orch.ExecuteAsync(profile, req, default);

            Assert.False(first.Success);
            Assert.False(second.Success);
            Assert.Contains("审批", first.Message);
            Assert.Contains("已有待审批", second.Message);
            Assert.Equal(1, approvalStore.GetByStatus(ApprovalStatus.Pending).Count);
            Assert.Equal(0, fake.CallCount);
        }
        finally { Cleanup(db); }
    }
}
