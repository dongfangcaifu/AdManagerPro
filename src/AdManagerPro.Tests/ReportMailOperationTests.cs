using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.Threading.Tasks;
using AdManagerPro.Core.Operations;
using AdManagerPro.Core.Tools.Reporting;
using Xunit;

namespace AdManagerPro.Tests;

public class ReportMailOperationTests
{
    private static ReportMailOperation MakeOp() => new(new ReportMailSender());
    private static LdapConnection FakeConnection() => new(new LdapDirectoryIdentifier("localhost", 389));

    [Fact]
    public async Task Execute_MissingMailProfileJson_Fails()
    {
        var op = MakeOp();
        var result = await op.ExecuteAsync(FakeConnection(), new OperationRequest("p", "ReportMail", "mail", new()), false, default);
        Assert.False(result.Success);
        Assert.Contains("MailProfileJson", result.Message);
    }

    [Fact]
    public async Task Execute_MissingTo_Fails()
    {
        var op = MakeOp();
        var p = new Dictionary<string, string> { ["MailProfileJson"] = "{}" };
        var result = await op.ExecuteAsync(FakeConnection(), new OperationRequest("p", "ReportMail", "mail", p), false, default);
        Assert.False(result.Success);
        Assert.Contains("To", result.Message);
    }
}