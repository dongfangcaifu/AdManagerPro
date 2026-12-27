using System;
using System.IO;
using AdManagerPro.Core.Configuration;
using Xunit;

namespace AdManagerPro.Tests;

public class DbPathsTests
{
    [Fact]
    public void Resolve_UsesEnvironmentOverride()
    {
        var expected = Path.Combine(Path.GetTempPath(), $"dbpaths_{Guid.NewGuid():N}", "admanager.db");
        var previous = Environment.GetEnvironmentVariable(DbPaths.EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(DbPaths.EnvVarName, expected);
            Assert.Equal(Path.GetFullPath(expected), DbPaths.Resolve());
        }
        finally
        {
            Environment.SetEnvironmentVariable(DbPaths.EnvVarName, previous);
        }
    }

    [Fact]
    public void DefaultDbPath_IsUnderSharedFolder()
    {
        var previous = Environment.GetEnvironmentVariable(DbPaths.EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(DbPaths.EnvVarName, null);
            var path = DbPaths.DefaultDbPath();
            Assert.EndsWith(Path.Combine("AdManagerPro", DbPaths.DbFileName), path);
        }
        finally
        {
            Environment.SetEnvironmentVariable(DbPaths.EnvVarName, previous);
        }
    }
}
