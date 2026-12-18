using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class OidcAuthorityRulesTests
{
    [Theory]
    [InlineData("http://localhost:7099", "http://localhost:7099")]
    [InlineData("http://localhost:7099/", "http://localhost:7099")]
    [InlineData("https://127.0.0.1:5001/idp/", "https://127.0.0.1:5001/idp")]
    [InlineData("  http://localhost:7099  ", "http://localhost:7099")]
    public void Development_honors_a_loopback_authority(string configured, string expected)
    {
        Assert.Equal(expected, OidcAuthorityRules.Resolve(configured, isDevelopment: true));
    }

    [Theory]
    [InlineData("http://localhost:7099")]
    [InlineData("https://127.0.0.1:5001")]
    public void Outside_development_the_override_is_ignored(string configured)
    {
        Assert.Equal(OidcAuthorityRules.GoogleAuthority, OidcAuthorityRules.Resolve(configured, isDevelopment: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_configured_means_google(string? configured)
    {
        Assert.Equal(OidcAuthorityRules.GoogleAuthority, OidcAuthorityRules.Resolve(configured, isDevelopment: true));
    }

    [Theory]
    [InlineData("https://idp.example.com")]            // not loopback
    [InlineData("http://192.168.1.10:7099")]            // private, but not loopback
    [InlineData("http://localhost.evil.example:7099")]  // loopback-looking host name
    [InlineData("http://user:pw@localhost:7099")]       // userinfo
    [InlineData("http://localhost:7099?x=1")]           // query
    [InlineData("http://localhost:7099/#frag")]         // fragment
    [InlineData("ftp://localhost:21")]                  // wrong scheme
    [InlineData("localhost:7099")]                      // not absolute
    [InlineData("not a url")]
    public void Development_still_refuses_anything_that_is_not_a_plain_loopback_url(string configured)
    {
        Assert.False(OidcAuthorityRules.TryNormalizeLoopback(configured, out _));
        Assert.Equal(OidcAuthorityRules.GoogleAuthority, OidcAuthorityRules.Resolve(configured, isDevelopment: true));
    }

    [Fact]
    public void Discovery_url_tolerates_a_trailing_slash()
    {
        Assert.Equal("http://localhost:7099/.well-known/openid-configuration", OidcAuthorityRules.DiscoveryUrl("http://localhost:7099/"));
        Assert.Equal("https://accounts.google.com/.well-known/openid-configuration", OidcAuthorityRules.DiscoveryUrl(OidcAuthorityRules.GoogleAuthority));
    }
}
