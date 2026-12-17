using System;
using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Domain;

public sealed class DomainSession : IDisposable
{
    private readonly LdapConnectionFactory _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LdapConnection? _conn;

    public DomainProfile Profile { get; }
    public string? CurrentDc { get; private set; }
    public UsernameFormat? CurrentFormat => Profile.LastWorkingFormat;

    public DomainSession(DomainProfile profile, LdapConnectionFactory factory)
    {
        Profile = profile;
        _factory = factory;
    }

    public async Task<LdapConnection> GetConnectionAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_conn != null) return _conn;
            var pwd = ProfileStore.Unprotect(Profile.EncryptedPassword);
            var (conn, dc, _) = await _factory.ConnectAsync(Profile, Profile.Username, pwd, ct);
            _conn = conn;
            CurrentDc = dc;
            return conn;
        }
        finally { _gate.Release(); }
    }

    // 同步 lambda 重载（保留原行为）
    public async Task<T> ExecuteAsync<T>(Func<LdapConnection, T> action, CancellationToken ct)
    {
        var conn = await GetConnectionAsync(ct);
        try { return action(conn); }
        catch (LdapException)
        {
            await ResetAsync(ct);
            conn = await GetConnectionAsync(ct);
            return action(conn);
        }
    }

    // 异步 lambda 重载（修复 fire-and-forget，供 ExecuteWithRetryAsync 使用）
    public async Task<T> ExecuteTaskAsync<T>(Func<LdapConnection, Task<T>> action, CancellationToken ct)
    {
        var conn = await GetConnectionAsync(ct);
        try { return await action(conn); }
        catch (LdapException)
        {
            await ResetAsync(ct);
            conn = await GetConnectionAsync(ct);
            return await action(conn);
        }
    }

    /// <summary>显式断开并重连。供 OperationOrchestrator 在 LDAP 断线重试时调用。</summary>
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

    public void Dispose() { _conn?.Dispose(); _gate.Dispose(); }
}