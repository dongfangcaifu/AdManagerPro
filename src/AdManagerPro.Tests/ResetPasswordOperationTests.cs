using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Threading.Tasks;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Operations.User;
using Xunit;

namespace AdManagerPro.Tests;

public class ResetPasswordOperationTests
{
    private static LdapConnection FakeConnection()
        => new(new LdapDirectoryIdentifier("localhost", 389));

    [Fact]
    public async Task Execute_EmptyTargetDn_Fails()
    {
        var op = new ResetPasswordOperation();
        var result = await op.ExecuteAsync(FakeConnection(), new OperationRequest("p", "ResetPassword", "", new()), false, default);
        Assert.False(result.Success);
        Assert.Contains("目标 DN", result.Message);
    }

    [Fact]
    public async Task Execute_LdapsDisabled_Fails()
    {
        var op = new ResetPasswordOperation();
        var conn = FakeConnection();
        conn.SessionOptions.SecureSocketLayer = false;
        var p = new Dictionary<string, string> { ["NewPassword"] = "abc" };
        var result = await op.ExecuteAsync(conn, new OperationRequest("p", "ResetPassword", "CN=x", p), false, default);
        Assert.False(result.Success);
        Assert.Contains("LDAPS", result.Message);
    }
}