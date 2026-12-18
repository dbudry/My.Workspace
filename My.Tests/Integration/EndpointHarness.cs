using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core.Serialization;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using My.DAL.Data;
using My.DAL.Models;
using My.Functions;
using My.Functions.Services;
using My.Shared.Constants;
using My.Shared.Validation;

namespace My.Tests.Integration;

/// <summary>
/// Runs the real Azure Function classes in-process against the real SQL Server database, with a fake
/// request, so an endpoint can be exercised the way the browser would (role gate, validation, rules, EF).
/// Sign-in (Google), email (ACS) and Google Drive are not exercised: the mailer and Drive service are the
/// real classes, but with no ACS or Drive settings they skip their work, as in a fresh install.
/// </summary>
public sealed class EndpointHarness : IAsyncDisposable
{
    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ServiceProvider provider;
    private readonly List<string> createdUserIds = new();

    public EndpointHarness()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(
            options => options.UseSqlServer(IntegrationTestConnection.ConnectionString),
            ServiceLifetime.Transient);
        services.AddValidatorsFromAssemblyContaining<CreateStopwatchItemDtoValidator>(ServiceLifetime.Singleton);
        services.AddSingleton<GoogleTokenEncryptor>();
        services.AddSingleton<GoogleDriveService>();
        services.AddSingleton<CrmDiscussionMailer>();
        services.AddScoped<CrmReminderService>();
        // Needed by the user-settings and Google Drive functions (same registrations as Program.cs).
        services.AddTransient<My.DAL.Repository.IRepositoryFactory, My.DAL.Repository.RepositoryFactory>();
        services.AddSingleton<AppMapper>();
        services.AddMemoryCache();
        services.Configure<WorkerOptions>(options => options.Serializer = new JsonObjectSerializer(WireOptions));
        provider = services.BuildServiceProvider();
    }

    public IServiceProvider Services => provider;

    public ApplicationDbContext NewDb() => provider.GetRequiredService<ApplicationDbContext>();

    /// <summary>Creates a user with the given scoped roles (e.g. <c>Constants.Roles.Editor</c>) in the CRM scope.</summary>
    public async Task<TestUser> CreateUserAsync(string name, params string[] crmRoles)
    {
        await using var db = NewDb();
        var id = Guid.NewGuid().ToString();
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}.{id[..6]}@example.com";
        var parts = name.Split(' ', 2);
        db.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            FirstName = parts[0],
            LastName = parts.Length > 1 ? parts[1] : "",
            IsActive = true,
            SecurityStamp = Guid.NewGuid().ToString()
        });
        var roleNames = new List<string>();
        foreach (var role in crmRoles)
        {
            var roleName = Constants.Roles.Scoped(role, Constants.Scopes.Crm);
            var roleId = await db.Roles.Where(r => r.Name == roleName).Select(r => r.Id).SingleAsync();
            db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<string> { UserId = id, RoleId = roleId });
            roleNames.Add(roleName);
        }
        await db.SaveChangesAsync();
        createdUserIds.Add(id);
        return new TestUser(id, name, email, roleNames);
    }

    /// <summary>Sets a user's CRM follow preferences (Settings → CRM).</summary>
    public async Task SetFollowPreferencesAsync(TestUser user, bool? personalDefault, bool notifyOnFollowedActivity)
    {
        await using var db = NewDb();
        var settings = await db.UserSettings.FirstOrDefaultAsync(s => s.UserId == user.Id);
        if (settings == null)
        {
            settings = new UserSettings { UserSettingsId = Guid.NewGuid().ToString(), UserId = user.Id };
            db.UserSettings.Add(settings);
        }
        settings.CrmFollowPersonalDefault = personalDefault;
        settings.CrmNotifyOnFollowedActivity = notifyOnFollowedActivity;
        await db.SaveChangesAsync();
    }

    /// <summary>Calls a function on <typeparamref name="T"/> by its <c>[Function]</c> name, like the Functions host would.</summary>
    public async Task<EndpointResult> CallAsync<T>(
        string functionName,
        TestUser? user,
        string method,
        string url,
        object? body = null,
        params string[] routeValues)
    {
        await using var scope = provider.CreateAsyncScope();
        var instance = ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider);
        var methodInfo = typeof(T).GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Single(m => m.GetCustomAttribute<FunctionAttribute>()?.Name == functionName);

        var context = new FakeFunctionContext(scope.ServiceProvider);
        var request = new FakeHttpRequestData(context, method, url, body, user);

        var args = new List<object?>();
        var routeIndex = 0;
        foreach (var parameter in methodInfo.GetParameters())
        {
            if (typeof(HttpRequestData).IsAssignableFrom(parameter.ParameterType)) args.Add(request);
            else if (parameter.ParameterType == typeof(string)) args.Add(routeValues[routeIndex++]);
            else if (parameter.ParameterType == typeof(CancellationToken)) args.Add(CancellationToken.None);
            else throw new InvalidOperationException($"Unsupported parameter {parameter.Name} on {functionName}.");
        }

        var task = (Task)methodInfo.Invoke(instance, args.ToArray())!;
        await task;
        var result = (IActionResult)task.GetType().GetProperty("Result")!.GetValue(task)!;
        return new EndpointResult(result);
    }

    public Task<EndpointResult> CrmAsync(string functionName, TestUser? user, string method, string url, object? body = null, params string[] routeValues) =>
        CallAsync<CrmFunctions>(functionName, user, method, url, body, routeValues);

    public async ValueTask DisposeAsync()
    {
        if (createdUserIds.Count > 0)
        {
            await using var db = NewDb();
            await db.UserSettings.Where(s => createdUserIds.Contains(s.UserId)).ExecuteDeleteAsync();
            await db.UserRoles.Where(r => createdUserIds.Contains(r.UserId)).ExecuteDeleteAsync();
            await db.Users.Where(u => createdUserIds.Contains(u.Id)).ExecuteDeleteAsync();
        }
        await provider.DisposeAsync();
    }

    public sealed record TestUser(string Id, string Name, string Email, IReadOnlyList<string> Roles)
    {
        public ClaimsPrincipal ToPrincipal()
        {
            var claims = new List<Claim>
            {
                new(Constants.Claims.UserId, Id),
                new(ClaimTypes.Name, Name),
                new(ClaimTypes.Email, Email)
            };
            claims.AddRange(Roles.Select(role => new Claim(ClaimTypes.Role, role)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
        }
    }

    /// <summary>The status code and typed value an endpoint returned.</summary>
    public sealed class EndpointResult
    {
        public IActionResult Raw { get; }
        public EndpointResult(IActionResult raw) => Raw = raw;

        public int Status => Raw switch
        {
            StatusCodeResult s => s.StatusCode,
            ObjectResult o => o.StatusCode ?? 200,
            ContentResult c => c.StatusCode ?? 200,
            FileResult => 200,
            EmptyResult => 200,
            _ => throw new InvalidOperationException("Unknown result " + Raw.GetType().Name)
        };

        public object? Value => (Raw as ObjectResult)?.Value;

        public T As<T>() => Value is T typed
            ? typed
            : throw new InvalidOperationException(
                $"Expected {typeof(T).Name} (status {Status}) but got {Value?.GetType().Name ?? "no body"}: {Value}");

        public override string ToString() => $"{Status} {Value}";
    }

    private sealed class FakeFunctionContext : FunctionContext
    {
        private readonly IServiceProvider services;
        public FakeFunctionContext(IServiceProvider services) => this.services = services;
        public override string InvocationId => "test";
        public override string FunctionId => "test";
        public override TraceContext TraceContext => throw new NotSupportedException();
        public override BindingContext BindingContext => throw new NotSupportedException();
        public override RetryContext RetryContext => throw new NotSupportedException();
        public override IServiceProvider InstanceServices { get => services; set => throw new NotSupportedException(); }
        public override FunctionDefinition FunctionDefinition => throw new NotSupportedException();
        public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();
        public override Microsoft.Azure.Functions.Worker.IInvocationFeatures Features => throw new NotSupportedException();
    }

    private sealed class FakeHttpRequestData : HttpRequestData
    {
        private readonly TestUser? user;
        private readonly byte[] body;
        private readonly Uri url;

        public FakeHttpRequestData(FunctionContext context, string method, string url, object? payload, TestUser? user) : base(context)
        {
            Method = method;
            this.url = new Uri("https://localhost" + (url.StartsWith('/') ? url : "/" + url));
            this.user = user;
            body = payload == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, WireOptions));
            Headers = new HttpHeadersCollection { { "Content-Type", "application/json" } };
        }

        public override Stream Body => new MemoryStream(body);
        public override HttpHeadersCollection Headers { get; }
        public override IReadOnlyCollection<IHttpCookie> Cookies { get; } = Array.Empty<IHttpCookie>();
        public override Uri Url => url;
        public override IEnumerable<ClaimsIdentity> Identities =>
            user == null ? new[] { new ClaimsIdentity() } : user.ToPrincipal().Identities;
        public override string Method { get; }
        public override HttpResponseData CreateResponse() => throw new NotSupportedException("Endpoints under test return IActionResult.");
    }
}
