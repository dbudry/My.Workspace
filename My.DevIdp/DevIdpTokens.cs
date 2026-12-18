using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace My.DevIdp;

/// <summary>A person the local test sign-in can sign in as.</summary>
public sealed record DevUser(string Email, string Name);

/// <summary>
/// Issues Google-shaped tokens signed with a throwaway key. The access token is itself a JWT so the API's
/// normal JWT validation accepts it (Google's real access tokens are opaque and checked another way).
/// </summary>
public sealed class DevIdpTokens
{
    public const string DefaultClientId = "local-test-client";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly RsaSecurityKey _key;
    private readonly SigningCredentials _credentials;

    public DevIdpTokens(string issuer, string clientId)
    {
        Issuer = issuer.TrimEnd('/');
        ClientId = clientId;
        var rsa = RSA.Create(2048);
        _key = new RsaSecurityKey(rsa) { KeyId = Guid.NewGuid().ToString("N")[..16] };
        _credentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256);
    }

    public string Issuer { get; }
    public string ClientId { get; }

    /// <summary>Stable per-email subject, so signing in again is the same user.</summary>
    public static string SubjectFor(string email) =>
        "devidp-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))[..21].ToLowerInvariant();

    /// <summary>OIDC at_hash: base64url of the left half of the SHA-256 of the access token.</summary>
    public static string AccessTokenHash(string accessToken)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(accessToken));
        return Base64UrlEncoder.Encode(hash.AsSpan(0, hash.Length / 2).ToArray());
    }

    public (string IdToken, string AccessToken) Issue(DevUser user, string? nonce, string scope, DateTimeOffset now)
    {
        var sub = SubjectFor(user.Email);
        var accessToken = Write(now, new List<Claim>
        {
            new("sub", sub),
            new("email", user.Email),
            new("email_verified", "true"),
            new("name", user.Name),
            new("scope", scope)
        });

        var idClaims = new List<Claim>
        {
            new("sub", sub),
            new("email", user.Email),
            new("email_verified", "true"),
            new("name", user.Name),
            new("azp", ClientId),
            new("at_hash", AccessTokenHash(accessToken))
        };
        if (!string.IsNullOrEmpty(nonce))
            idClaims.Add(new Claim("nonce", nonce));
        return (Write(now, idClaims), accessToken);
    }

    private string Write(DateTimeOffset now, IEnumerable<Claim> claims)
    {
        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: ClientId,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: now.Add(Lifetime).UtcDateTime,
            signingCredentials: _credentials);
        token.Payload["iat"] = now.ToUnixTimeSeconds();
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Claims of an access token this provider issued and that has not expired, or null.</summary>
    public IReadOnlyDictionary<string, string>? ReadAccessToken(string token)
    {
        try
        {
            // MapInboundClaims = false keeps "sub"/"email" under their JWT names; the default
            // handler renames them, which dropped "sub" from /userinfo and stalled the browser library.
            var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = Issuer,
                ValidAudience = ClientId,
                IssuerSigningKey = _key,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true
            }, out _);
            return principal.Claims
                .Where(c => c.Type is "sub" or "email" or "email_verified" or "name")
                .GroupBy(c => c.Type)
                .ToDictionary(g => g.Key, g => g.First().Value);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The public key set served at the JWKS endpoint.</summary>
    public object Jwks()
    {
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(_key);
        return new
        {
            keys = new[]
            {
                new { kty = jwk.Kty, use = "sig", alg = "RS256", kid = jwk.Kid, n = jwk.N, e = jwk.E }
            }
        };
    }
}
