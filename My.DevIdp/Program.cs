using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using My.DevIdp;
using My.Shared.Rules;

// LOCAL TEST identity provider. A stand-in for Google sign-in so the app can be run and tested on a
// developer machine with no Google OAuth client. No passwords: whoever can reach it can sign in as anyone.
// It only serves requests from this machine and only redirects back to loopback addresses.

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["urls"] ?? "http://localhost:7099");
var app = builder.Build();

var issuer = (builder.Configuration["DevIdp:Issuer"] ?? builder.Configuration["urls"] ?? "http://localhost:7099").Split(';')[0].TrimEnd('/');
if (!OidcAuthorityRules.TryNormalizeLoopback(issuer, out issuer))
    throw new InvalidOperationException("The local test identity provider only runs on a loopback address.");
var clientId = builder.Configuration["DevIdp:ClientId"] ?? DevIdpTokens.DefaultClientId;
var domain = builder.Configuration["DevIdp:EmailDomain"] ?? "example.com";
var tokens = new DevIdpTokens(issuer, clientId);

var users = new List<DevUser>
{
    new($"admin@{domain}", "Dev Admin"),
    new($"manager@{domain}", "Dev Manager"),
    new($"user@{domain}", "Dev User")
};

const string SessionCookie = "devidp_user";

// Anyone off this machine is refused outright.
app.Use(async (context, next) =>
{
    if (context.Connection.RemoteIpAddress is { } ip && !IPAddress.IsLoopback(ip))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("The local test identity provider only answers requests from this machine.");
        return;
    }
    // The SPA reads the discovery document and keys cross-origin.
    context.Response.Headers["Access-Control-Allow-Origin"] = "*";
    if (HttpMethods.IsOptions(context.Request.Method))
    {
        context.Response.Headers["Access-Control-Allow-Headers"] = "authorization, content-type";
        context.Response.Headers["Access-Control-Allow-Methods"] = "GET, OPTIONS";
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return;
    }
    await next();
});

app.MapGet("/.well-known/openid-configuration", () => Results.Json(new
{
    issuer,
    authorization_endpoint = issuer + "/authorize",
    jwks_uri = issuer + "/jwks",
    userinfo_endpoint = issuer + "/userinfo",
    response_types_supported = new[] { "id_token token", "id_token" },
    subject_types_supported = new[] { "public" },
    id_token_signing_alg_values_supported = new[] { "RS256" },
    scopes_supported = new[] { "openid", "email", "profile" },
    claims_supported = new[] { "sub", "email", "email_verified", "name", "nonce", "at_hash" }
}));

app.MapGet("/jwks", () => Results.Json(tokens.Jwks()));

app.MapGet("/userinfo", (HttpContext http) =>
{
    var header = http.Request.Headers.Authorization.ToString();
    var claims = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? tokens.ReadAccessToken(header["Bearer ".Length..].Trim())
        : null;
    return claims == null ? Results.Unauthorized() : Results.Json(claims);
});

app.MapGet("/", () => Results.Content(Page("Local test identity provider",
    "<p>This stands in for Google sign-in on this machine. It is started by <code>Scripts/dev-local.sh</code>.</p>" +
    "<p>Issuer: <code>" + H(issuer) + "</code></p>"), "text/html"));

app.MapGet("/authorize", (HttpContext http) =>
{
    var q = http.Request.Query;
    var request = new AuthRequest(q["client_id"], q["redirect_uri"], q["response_type"], q["scope"], q["state"], q["nonce"]);
    var problem = Validate(request);
    if (problem != null)
        return Results.Content(Page("Can't sign in", "<p>" + H(problem) + "</p>"), "text/html", Encoding.UTF8, 400);

    // Silent renewal: reuse the chosen person, or tell the app a sign-in is needed.
    // Google answers "no session" with interaction_required (the app's silent-login fallback
    // keys off that exact value), so this provider does the same rather than login_required.
    if (string.Equals(q["prompt"], "none", StringComparison.Ordinal))
    {
        var remembered = http.Request.Cookies[SessionCookie];
        var person = remembered == null ? null : users.FirstOrDefault(u => u.Email == remembered) ?? FromEmail(remembered);
        return person == null
            ? Results.Redirect(request.RedirectUri + "#error=interaction_required&state=" + Uri.EscapeDataString(request.State ?? ""))
            : Results.Redirect(Complete(request, person));
    }

    return Results.Content(Picker(request, users), "text/html");
});

app.MapPost("/authorize", async (HttpContext http) =>
{
    var form = await http.Request.ReadFormAsync();
    var request = new AuthRequest(form["client_id"], form["redirect_uri"], form["response_type"], form["scope"], form["state"], form["nonce"]);
    var problem = Validate(request);
    if (problem != null)
        return Results.Content(Page("Can't sign in", "<p>" + H(problem) + "</p>"), "text/html", Encoding.UTF8, 400);

    var email = (form["email"].ToString() is { Length: > 0 } typed ? typed : form["pick"].ToString()).Trim();
    var person = FromEmail(email);
    if (person == null)
        return Results.Content(Picker(request, users, "Enter a valid email address."), "text/html", Encoding.UTF8, 400);

    http.Response.Cookies.Append(SessionCookie, person.Email, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax });
    return Results.Redirect(Complete(request, person));
});

Console.WriteLine("==========================================================================");
Console.WriteLine(" LOCAL TEST IDENTITY PROVIDER  (not Google, no passwords, this machine only)");
Console.WriteLine($" issuer {issuer}   client id {clientId}");
Console.WriteLine("==========================================================================");
app.Run();

string? Validate(AuthRequest r)
{
    if (!string.Equals(r.ClientId, clientId, StringComparison.Ordinal))
        return "Unknown client id.";
    if (!OidcAuthorityRules.TryNormalizeLoopback(r.RedirectUri, out _))
        return "The redirect address must be on this machine (localhost).";
    var types = (r.ResponseType ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (!types.Contains("id_token"))
        return "Only the id_token and id_token token response types are supported.";
    return null;
}

DevUser? FromEmail(string email)
{
    email = email.Trim();
    var at = email.IndexOf('@');
    if (at <= 0 || at == email.Length - 1 || email.Contains(' ') || email.Length > 254)
        return null;
    var known = users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
    return known ?? new DevUser(email, email[..at]);
}

string Complete(AuthRequest r, DevUser person)
{
    var scope = string.IsNullOrWhiteSpace(r.Scope) ? "openid email profile" : r.Scope!;
    var (idToken, accessToken) = tokens.Issue(person, r.Nonce, scope, DateTimeOffset.UtcNow);
    var parts = new List<string> { "id_token=" + idToken };
    if ((r.ResponseType ?? "").Split(' ').Contains("token"))
    {
        parts.Add("access_token=" + accessToken);
        parts.Add("token_type=Bearer");
        parts.Add("expires_in=" + (int)DevIdpTokens.Lifetime.TotalSeconds);
        parts.Add("scope=" + Uri.EscapeDataString(scope));
    }
    if (!string.IsNullOrEmpty(r.State))
        parts.Add("state=" + Uri.EscapeDataString(r.State));
    return r.RedirectUri + "#" + string.Join("&", parts);
}

static string H(string? value) => HtmlEncoder.Default.Encode(value ?? "");

static string Page(string title, string body) =>
    "<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'>" +
    "<title>" + H(title) + "</title><style>body{font:16px system-ui;max-width:34rem;margin:3rem auto;padding:0 1rem}" +
    "button{font:inherit;padding:.5rem .9rem;margin:.2rem 0;width:100%;text-align:left;cursor:pointer}" +
    "input{font:inherit;padding:.5rem;width:100%;box-sizing:border-box}.warn{background:#fff3bf;padding:.6rem .8rem;border-radius:6px}</style>" +
    "<h1>" + H(title) + "</h1>" + body;

static string Picker(AuthRequest r, IEnumerable<DevUser> users, string? error = null)
{
    var hidden = new StringBuilder();
    void Hidden(string name, string? value) =>
        hidden.Append("<input type=hidden name=").Append(name).Append(" value='").Append(H(value)).Append("'>");
    Hidden("client_id", r.ClientId); Hidden("redirect_uri", r.RedirectUri); Hidden("response_type", r.ResponseType);
    Hidden("scope", r.Scope); Hidden("state", r.State); Hidden("nonce", r.Nonce);

    var buttons = string.Concat(users.Select(u =>
        "<button name=pick value='" + H(u.Email) + "'>" + H(u.Name) + " &lt;" + H(u.Email) + "&gt;</button>"));
    return Page("Sign in (local test)",
        "<p class=warn>LOCAL TEST sign-in. This is not Google and has no passwords. Pick anyone, or type an email address.</p>" +
        (error == null ? "" : "<p class=warn>" + H(error) + "</p>") +
        "<form method=post action=/authorize>" + hidden + buttons +
        "<p><label>Or another email<br><input name=email type=email placeholder='someone@example.com'></label></p>" +
        "<button type=submit>Sign in with that email</button></form>");
}

internal sealed record AuthRequest(string? ClientId, string? RedirectUri, string? ResponseType, string? Scope, string? State, string? Nonce);
