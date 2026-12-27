using AdManagerPro.Core.Utils;
using Xunit;

namespace AdManagerPro.Tests;

public class LdapFilterTests
{
    [Fact]
    public void Escape_Null_ReturnsEmpty() => Assert.Equal("", LdapFilter.Escape(null));

    [Fact]
    public void Escape_Empty_ReturnsEmpty() => Assert.Equal("", LdapFilter.Escape(""));

    [Fact]
    public void Escape_PlainText_ReturnsUnchanged() => Assert.Equal("zhangsan", LdapFilter.Escape("zhangsan"));

    [Theory]
    [InlineData("*", "\\2a")]
    [InlineData("(", "\\28")]
    [InlineData(")", "\\29")]
    [InlineData("\\", "\\5c")]
    public void Escape_SpecialChars_AreEscaped(string input, string expected)
        => Assert.Equal(expected, LdapFilter.Escape(input));

    [Fact]
    public void Escape_NullChar_IsEscaped() => Assert.Equal("\\00", LdapFilter.Escape("\0"));

    [Fact]
    public void Escape_MixedInput_EscapesAll() => Assert.Equal("a\\2ab\\28c\\29", LdapFilter.Escape("a*b(c)"));

    [Fact]
    public void Escape_Chinese_Unchanged() => Assert.Equal("张三", LdapFilter.Escape("张三"));
}