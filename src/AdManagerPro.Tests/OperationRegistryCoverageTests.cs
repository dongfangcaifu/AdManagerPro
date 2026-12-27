using System;
using System.Collections.Generic;
using System.Linq;
using AdManagerPro.Core.Operations;
using Xunit;

namespace AdManagerPro.Tests;

public class OperationRegistryCoverageTests
{
    [Fact]
    public void Registry_CoversAllIAdOperationTypes()
    {
        var allTypes = typeof(IAdOperation).Assembly.GetTypes()
            .Where(t => typeof(IAdOperation).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
            .ToList();

        var registeredTypes = new HashSet<Type>(
            OperationRegistry.CreateAll().Select(o => o.GetType()));

        var missing = allTypes.Where(t => !registeredTypes.Contains(t)).ToList();

        Assert.True(missing.Count == 0,
            "以下 IAdOperation 未注册到 OperationRegistry: " +
            string.Join(", ", missing.Select(t => t.FullName ?? t.Name)));
    }
}