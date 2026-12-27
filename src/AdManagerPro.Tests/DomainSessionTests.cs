using System;
using System.DirectoryServices.Protocols;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Core.Domain;
using Xunit;

namespace AdManagerPro.Tests;

/// <summary>
/// 重试语义回归测试：只在“建立连接”阶段重试；请求发出后遇到 LDAP 异常绝不重放。
/// </summary>
public class DomainSessionTests
{
    private static DomainProfile MakeProfile() => new()
    {
        Id = "session-test",
        DomainDns = "example.com",
        Username = "admin"
    };

    private static LdapConnection DummyConnection()
        => new(new LdapDirectoryIdentifier("localhost", 389));

    [Fact]
    public async Task Action_ThrowsLdapException_IsNotReplayed()
    {
        var actionCalls = 0;
        var connectorCalls = 0;

        using var session = new DomainSession(MakeProfile(), ct =>
        {
            connectorCalls++;
            return Task.FromResult((DummyConnection(), $"dc{connectorCalls}"));
        });

        Func<LdapConnection, Task<int>> action = conn =>
        {
            actionCalls++;
            throw new LdapException("连接中途断开");
        };

        await Assert.ThrowsAsync<LdapException>(() => session.ExecuteTaskAsync(action, default));

        // 关键断言：写操作绝不能被重放第二次
        Assert.Equal(1, actionCalls);
        Assert.Equal(1, connectorCalls);

        // 连接已被丢弃：下一次调用会重新建立连接
        var value = await session.ExecuteTaskAsync(conn => Task.FromResult(7), default);
        Assert.Equal(7, value);
        Assert.Equal(2, connectorCalls);
    }

    [Fact]
    public async Task Connect_FailsOnce_IsRetriedOnce()
    {
        var connectorCalls = 0;

        using var session = new DomainSession(MakeProfile(), ct =>
        {
            connectorCalls++;
            if (connectorCalls == 1)
            {
                throw new LdapException("首次建连失败");
            }

            return Task.FromResult((DummyConnection(), "dc-good"));
        });

        var value = await session.ExecuteTaskAsync(conn => Task.FromResult(42), default);

        Assert.Equal(42, value);
        Assert.Equal(2, connectorCalls);
        Assert.Equal("dc-good", session.CurrentDc);
    }

    [Fact]
    public async Task Connect_FailsTwice_PropagatesLdapException()
    {
        var connectorCalls = 0;

        using var session = new DomainSession(MakeProfile(), ct =>
        {
            connectorCalls++;
            throw new LdapException("域控全部不可达");
        });

        await Assert.ThrowsAsync<LdapException>(
            () => session.ExecuteTaskAsync(conn => Task.FromResult(1), default));

        Assert.Equal(2, connectorCalls);
    }

    [Fact]
    public async Task ConcurrentCalls_AreSerialized()
    {
        var active = 0;
        var maxActive = 0;

        using var session = new DomainSession(MakeProfile(), ct =>
            Task.FromResult((DummyConnection(), "dc1")));

        async Task<int> Body(LdapConnection conn)
        {
            var current = Interlocked.Increment(ref active);
            if (current > maxActive) maxActive = current;
            await Task.Delay(20);
            Interlocked.Decrement(ref active);
            return 1;
        }

        var results = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => session.ExecuteTaskAsync(Body, default)));

        Assert.All(results, r => Assert.Equal(1, r));
        Assert.Equal(1, maxActive);
    }
}
