using System;
using System.Linq;
using AdManagerPro.Core.Operations;
using Xunit;

namespace AdManagerPro.Tests;

public class OperationRegistryTests
{
    [Fact]
    public void CreateAll_NamesAreUnique()
    {
        var ops = OperationRegistry.CreateAll();
        var names = ops.Select(o => o.Name).ToList();

        Assert.All(names, n => Assert.False(string.IsNullOrWhiteSpace(n)));
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void CreateAll_CoversAllOperationsUsedByDesktopAndService()
    {
        var names = OperationRegistry.CreateAll().Select(o => o.Name).ToList();

        Assert.Contains("ResetPassword", names);
        Assert.Contains("CreateUser", names);
        Assert.Contains("MoveUser", names);
        Assert.Contains("MoveComputer", names);
        Assert.Contains("ReportMail", names);
        Assert.Contains("GpoBackup", names);
        Assert.Contains("UnlockUser", names);
        Assert.True(names.Count >= 25, $"注册表只包含 {names.Count} 个操作");
    }
}
