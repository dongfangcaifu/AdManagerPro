using System;
using System.DirectoryServices.Protocols;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;

[assembly: InternalsVisibleTo("AdManagerPro.Tests")]

namespace AdManagerPro.Core.Domain;

public sealed class DomainSession : IDisposable
{
    private readonly Func<CancellationToken, Task<(LdapConnection Connection, string Dc)>> _connector;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // 会话级串行锁：LdapConnection 不是线程安全的，同一会话上的请求必须串行执行。
    private readonly SemaphoreSlim _opGate = new(1, 1);

    private LdapConnection? _conn;

    public DomainProfile Profile { get; }
    public string? CurrentDc { get; private set; }
    public UsernameFormat? CurrentFormat => Profile.LastWorkingFormat;

    public DomainSession(DomainProfile profile, LdapConnectionFactory factory)
        : this(profile, CreateConnector(profile, factory))
    {
    }

    /// <summary>测试用：直接注入“建立连接”的实现，绕开真实 LDAP。</summary>
    internal DomainSession(
        DomainProfile profile,
        Func<CancellationToken, Task<(LdapConnection Connection, string Dc)>> connector)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
    }

    private static Func<CancellationToken, Task<(LdapConnection Connection, string Dc)>> CreateConnector(
        DomainProfile profile, LdapConnectionFactory factory)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        if (factory == null) throw new ArgumentNullException(nameof(factory));

        return async ct =>
        {
            var pwd = ProfileStore.Unprotect(profile.EncryptedPassword);
            var (conn, dc, _) = await factory.ConnectAsync(profile, profile.Username, pwd, ct);
            return (conn, dc);
        };
    }

    public async Task<LdapConnection> GetConnectionAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_conn != null) return _conn;

            var (conn, dc) = await _connector(ct);
            _conn = conn;
            CurrentDc = dc;
            return conn;
        }
        finally { _gate.Release(); }
    }

    /// <summary>同步 lambda 重载，供只需要读的场景使用（例如备份导出）。</summary>
    public Task<T> ExecuteAsync<T>(Func<LdapConnection, T> action, CancellationToken ct)
        => ExecuteCoreAsync(conn => Task.FromResult(action(conn)), ct);

    /// <summary>异步 lambda 重载（供 OperationOrchestrator / ExecuteWithRetryAsync 使用）。</summary>
    public Task<T> ExecuteTaskAsync<T>(Func<LdapConnection, Task<T>> action, CancellationToken ct)
        => ExecuteCoreAsync(action, ct);

    /// <summary>
    /// 会话级串行执行一次 LDAP 操作。
    /// 重试语义（重要）：
    ///  1) 只在“建立连接”阶段失败时重试一次 —— 此时业务请求还没有发出，重试不会产生副作用；
    ///  2) 请求一旦发出并抛出 LdapException（连接可能中途断开），只丢弃连接并向上抛，
    ///     绝不重放 —— 否则禁用用户、改密码这类写操作可能被执行两次。
    /// </summary>
    private async Task<T> ExecuteCoreAsync<T>(Func<LdapConnection, Task<T>> action, CancellationToken ct)
    {
        await _opGate.WaitAsync(ct);
        try
        {
            LdapConnection conn;
            try
            {
                conn = await GetConnectionAsync(ct);
            }
            catch (LdapException ex)
            {
                Serilog.Log.Warning(ex, "建立连接阶段失败，丢弃会话后重试一次 profileId={ProfileId}", Profile.Id);
                await ResetAsync(ct);
                conn = await GetConnectionAsync(ct);
            }

            try
            {
                return await action(conn);
            }
            catch (LdapException ex)
            {
                // 请求已发出，结果未知：只重置连接，不重放。
                Serilog.Log.Warning(ex,
                    "请求已发出后连接异常，丢弃连接且不重放 profileId={ProfileId} op={Op}",
                    Profile.Id, action.Method.Name);
                await ResetAsync(ct);
                throw;
            }
        }
        finally
        {
            _opGate.Release();
        }
    }

    /// <summary>显式断开并重连。</summary>
    public async Task ReconnectAsync(CancellationToken ct)
    {
        await ResetAsync(ct);
        await GetConnectionAsync(ct);
    }

    private async Task ResetAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { _conn?.Dispose(); _conn = null; CurrentDc = null; }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        _conn?.Dispose();
        _gate.Dispose();
        _opGate.Dispose();
    }
}
