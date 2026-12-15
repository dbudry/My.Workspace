using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using My.Client.Services;
using My.Shared.Dtos.UserSettings;
using Xunit;

namespace My.Tests.Services;

/// <summary>
/// GetTimeZoneInfo() used to re-resolve TimeZoneInfo.FindSystemTimeZoneById on every call —
/// fine once, but a 40k-row Reports pull drove it into the hundreds of thousands of calls.
/// Covers the memoization fix: same TimeZone id -> same cached instance; a changed id ->
/// a freshly resolved one.
/// </summary>
public class UserSettingsServiceTimeZoneCachingTests
{
    [Fact]
    public async Task Repeated_calls_with_an_unchanged_timezone_return_the_same_instance()
    {
        var handler = new SettingsHandler("America/New_York");
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://localhost:7047/api/") };
        var service = new UserSettingsService(new StubFactory(http), new MemoryJs(), new RecordingNav());

        await service.GetSettingsAsync();
        var first = service.GetTimeZoneInfo();
        var second = service.GetTimeZoneInfo();

        Assert.Same(first, second);
        Assert.Equal("America/New_York", first.Id);
    }

    [Fact]
    public async Task A_changed_timezone_id_resolves_a_new_instance()
    {
        var handler = new SettingsHandler("America/New_York");
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://localhost:7047/api/") };
        var service = new UserSettingsService(new StubFactory(http), new MemoryJs(), new RecordingNav());

        await service.GetSettingsAsync();
        var original = service.GetTimeZoneInfo();

        handler.NextPutTimeZone = "America/Chicago";
        await service.UpdateSettingsAsync(new UpdateUserSettingsDto { TimeZone = "America/Chicago" });
        var updated = service.GetTimeZoneInfo();

        Assert.NotSame(original, updated);
        Assert.Equal("America/Chicago", updated.Id);
    }

    [Fact]
    public async Task InvalidateCache_then_a_different_server_value_resolves_a_new_instance()
    {
        var handler = new SettingsHandler("America/New_York");
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://localhost:7047/api/") };
        var service = new UserSettingsService(new StubFactory(http), new MemoryJs(), new RecordingNav());

        await service.GetSettingsAsync();
        var original = service.GetTimeZoneInfo();

        service.InvalidateCache();
        handler.NextGetTimeZone = "America/Chicago";
        await service.GetSettingsAsync();
        var updated = service.GetTimeZoneInfo();

        Assert.NotSame(original, updated);
        Assert.Equal("America/Chicago", updated.Id);
    }

    private sealed class SettingsHandler : HttpMessageHandler
    {
        public string NextGetTimeZone { get; set; }
        public string? NextPutTimeZone { get; set; }

        public SettingsHandler(string initialTimeZone) => NextGetTimeZone = initialTimeZone;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var timeZone = request.Method == HttpMethod.Put ? (NextPutTimeZone ?? NextGetTimeZone) : NextGetTimeZone;
            var dto = new UserSettingsDto { UserSettingsId = "id", UserId = "user", TimeZone = timeZone };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(dto)
            });
        }
    }

    private sealed class StubFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;
        public StubFactory(HttpClient client) => _client = client;
        public HttpClient CreateClient(string name) => _client;
    }

    /// <summary>
    /// Dictionary-backed, matching UserSettingsGoogleConnectUrlTests.cs's MemoryJs — a
    /// no-op double here would silently diverge if a later test in this file exercises an
    /// empty-TimeZone auto-detect path or any localStorage round-trip.
    /// </summary>
    private sealed class MemoryJs : IJSRuntime
    {
        private readonly Dictionary<string, string?> _store = new(StringComparer.Ordinal);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "localStorage.getItem")
            {
                var key = (string)args![0]!;
                _store.TryGetValue(key, out var value);
                return ValueTask.FromResult((TValue)(object?)value!);
            }

            if (identifier == "localStorage.setItem")
                _store[(string)args![0]!] = args[1]?.ToString();
            else if (identifier == "localStorage.removeItem")
                _store.Remove((string)args![0]!);

            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);
    }

    private sealed class RecordingNav : NavigationManager
    {
        public RecordingNav() => Initialize("https://localhost:7047/", "https://localhost:7047/settings");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }
}
