namespace My.Shared.Rules;

/// <summary>
/// Which OpenID Connect authority the API trusts to sign tokens. Always Google, except that a local
/// development host may point it at a local test identity provider (see docs/LOCAL-TESTING.md).
/// This is a trust root, so an override is only honored when the host is running in Development
/// and the authority is a loopback address; anywhere else the value is ignored.
/// </summary>
public static class OidcAuthorityRules
{
    public const string GoogleAuthority = "https://accounts.google.com";

    /// <summary>Env var / setting naming a local test identity provider. Ignored outside Development.</summary>
    public const string LocalAuthorityEnvKey = "Google__OidcAuthority";

    /// <summary>The authority to validate tokens against: Google, or a loopback override in Development.</summary>
    public static string Resolve(string? configured, bool isDevelopment)
    {
        if (!isDevelopment || string.IsNullOrWhiteSpace(configured))
            return GoogleAuthority;

        return TryNormalizeLoopback(configured, out var authority) ? authority : GoogleAuthority;
    }

    /// <summary>True when <paramref name="authority"/> is a plain http(s) loopback URL; returns it without a trailing slash.</summary>
    public static bool TryNormalizeLoopback(string? value, out string authority)
    {
        authority = GoogleAuthority;
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;
        if (!uri.IsLoopback)
            return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;

        authority = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return true;
    }

    /// <summary>Discovery document URL for an authority.</summary>
    public static string DiscoveryUrl(string authority) =>
        authority.TrimEnd('/') + "/.well-known/openid-configuration";
}
