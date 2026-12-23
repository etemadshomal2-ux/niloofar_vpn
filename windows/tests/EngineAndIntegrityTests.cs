using NiloofarVPN.Windows.Services;
using Xunit;

namespace NiloofarVPN.Windows.Tests;

public sealed class EngineAndIntegrityTests
{
    [Fact]
    public void ParseCountries_HandlesTimestampedEngineOutput()
    {
        const string output = """
            12:00:00 Available exit countries:
            12:00:00   CA   Canada                  2 servers, 1 city
            12:00:00   US   United States           4 servers, 2 cities
            12:00:00   XX   Unavailable             0 servers, 0 cities
            """;

        var countries = FfVpnEngine.ParseCountries(output);

        Assert.Collection(
            countries.OrderBy(country => country.Code),
            country =>
            {
                Assert.Equal("CA", country.Code);
                Assert.Equal("Canada", country.Name);
                Assert.Equal(2, country.Servers);
            },
            country =>
            {
                Assert.Equal("US", country.Code);
                Assert.Equal("United States", country.Name);
                Assert.Equal(4, country.Servers);
            });
    }

    [Fact]
    public void PinnedEngineDigest_IsAValidSha256Value()
    {
        Assert.Equal(64, FfVpnDownloader.EngineSha256.Length);
        Assert.All(FfVpnDownloader.EngineSha256, character =>
            Assert.True(Uri.IsHexDigit(character)));
    }

    [Fact]
    public void VerifySha256_AcceptsExpectedDigestAndRejectsTampering()
    {
        var content = System.Text.Encoding.UTF8.GetBytes("known test payload");
        const string digest = "583cd42ddaa010dc43500069d88dc9f488f5b82e93de2372960b2b147ab2975b";
        Assert.True(FfVpnDownloader.VerifySha256(content, digest));
        Assert.False(FfVpnDownloader.VerifySha256(content, new string('0', 64)));
    }
}
