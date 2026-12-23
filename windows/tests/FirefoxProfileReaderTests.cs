using NiloofarVPN.Windows.Services;
using Xunit;

namespace NiloofarVPN.Windows.Tests;

public sealed class FirefoxProfileReaderTests
{
    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF", true)]
    [InlineData("not-a-token", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidSessionToken_RequiresExactly64HexCharacters(string? token, bool expected)
    {
        Assert.Equal(expected, FirefoxProfileReader.IsValidSessionToken(token));
    }

    [Fact]
    public void ParseSessionToken_ReadsOnlyAccountDataSessionToken()
    {
        const string token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            accountData = new { sessionToken = token }
        });
        Assert.Equal(token, FirefoxProfileReader.ParseSessionToken(json));
    }

    [Fact]
    public void ParseSessionToken_RejectsMissingOrInvalidToken()
    {
        Assert.Null(FirefoxProfileReader.ParseSessionToken("""{"accountData":{}}"""));
        Assert.Null(FirefoxProfileReader.ParseSessionToken("""{"accountData":{"sessionToken":"wrong"}}"""));
    }
}
