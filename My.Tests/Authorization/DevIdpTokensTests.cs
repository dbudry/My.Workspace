using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using My.DevIdp;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace My.Tests.Authorization;

/// <summary>
/// The local test sign-in provider must hand out tokens the API and the browser's OIDC library accept
/// exactly as they would Google's. These pin the shape the sign-in flow depends on.
/// </summary>
public class DevIdpTokensTests
{
    private const string Issuer = "http://localhost:7099";
    private static readonly DevUser Admin = new("admin@example.com", "Dev Admin");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static DevIdpTokens NewTokens() => new(Issuer + "/", DevIdpTokens.DefaultClientId);

    private static TokenValidationParameters ApiStyleParameters(DevIdpTokens tokens)
    {
        // Same shape AuthMiddleware validates with: issuer, audience (client id), lifetime, signing keys from JWKS.
        var jwks = new JsonWebKeySet(JsonSerializer.Serialize(tokens.Jwks()));
        return new TokenValidationParameters
        {
            ValidIssuer = tokens.Issuer,
            ValidAudience = tokens.ClientId,
            IssuerSigningKeys = jwks.GetSigningKeys(),
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true
        };
    }

    [Fact]
    public void Access_token_validates_like_the_api_expects()
    {
        var tokens = NewTokens();
        var (_, accessToken) = tokens.Issue(Admin, "n", "openid profile email", Now);

        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
            .ValidateToken(accessToken, ApiStyleParameters(tokens), out _);

        Assert.Equal("admin@example.com", principal.FindFirst("email")?.Value);
        Assert.Equal("true", principal.FindFirst("email_verified")?.Value);
        Assert.Equal(DevIdpTokens.SubjectFor(Admin.Email), principal.FindFirst("sub")?.Value);
    }

    [Fact]
    public void Id_token_carries_nonce_audience_azp_and_a_correct_at_hash()
    {
        var tokens = NewTokens();
        var (idToken, accessToken) = tokens.Issue(Admin, "nonce-123", "openid", Now);

        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
            .ValidateToken(idToken, ApiStyleParameters(tokens), out var validated);

        Assert.Equal("nonce-123", principal.FindFirst("nonce")?.Value);
        Assert.Equal(DevIdpTokens.DefaultClientId, principal.FindFirst("azp")?.Value);
        Assert.Equal(DevIdpTokens.AccessTokenHash(accessToken), principal.FindFirst("at_hash")?.Value);
        Assert.Equal(Issuer, validated.Issuer); // trailing slash on the constructor argument is trimmed
    }

    [Fact]
    public void Id_token_omits_nonce_when_none_was_requested()
    {
        var tokens = NewTokens();
        var (idToken, _) = tokens.Issue(Admin, null, "openid", Now);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(idToken);

        Assert.DoesNotContain(jwt.Claims, c => c.Type == "nonce");
    }

    [Fact]
    public void Userinfo_claims_keep_their_jwt_names_so_the_browser_library_finds_sub()
    {
        // Regression: the default JWT handler renames "sub"/"email" on read, which silently dropped
        // "sub" from /userinfo and left the browser stuck on "Completing sign-in…".
        var tokens = NewTokens();
        var (_, accessToken) = tokens.Issue(Admin, "n", "openid", Now);

        var claims = tokens.ReadAccessToken(accessToken);

        Assert.NotNull(claims);
        Assert.Equal(DevIdpTokens.SubjectFor(Admin.Email), claims!["sub"]);
        Assert.Equal("admin@example.com", claims["email"]);
        Assert.Equal("Dev Admin", claims["name"]);
    }

    [Fact]
    public void Userinfo_refuses_expired_garbage_and_foreign_tokens()
    {
        var tokens = NewTokens();
        var (_, expired) = tokens.Issue(Admin, "n", "openid", Now - DevIdpTokens.Lifetime - TimeSpan.FromMinutes(10));
        var (_, foreign) = NewTokens().Issue(Admin, "n", "openid", Now); // signed with another provider's key

        Assert.Null(tokens.ReadAccessToken(expired));
        Assert.Null(tokens.ReadAccessToken(foreign));
        Assert.Null(tokens.ReadAccessToken("not-a-token"));
    }

    [Fact]
    public void Subject_is_stable_per_email_regardless_of_case_and_padding()
    {
        Assert.Equal(DevIdpTokens.SubjectFor("admin@example.com"), DevIdpTokens.SubjectFor("  Admin@Example.com "));
        Assert.NotEqual(DevIdpTokens.SubjectFor("admin@example.com"), DevIdpTokens.SubjectFor("user@example.com"));
    }

    [Fact]
    public void Tokens_from_another_instance_do_not_validate_because_the_key_is_throwaway()
    {
        var a = NewTokens();
        var b = NewTokens();
        var (_, accessToken) = b.Issue(Admin, "n", "openid", Now);

        Assert.ThrowsAny<SecurityTokenException>(() =>
            new JwtSecurityTokenHandler().ValidateToken(accessToken, ApiStyleParameters(a), out _));
    }
}
