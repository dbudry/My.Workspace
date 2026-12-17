using System.Net;
using My.Client.Services;
using Xunit;

namespace My.Tests.Services;

/// <summary>
/// <c>CrmService.ListAllAsync</c> must tell a failed page request apart from a set too large to
/// finish within <see cref="CrmService.MaxPages"/> pages — only the first can be fixed by retrying.
/// </summary>
public class CrmServiceListAllTests
{
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpResponseMessage> respond;
        public int CallCount;

        public ScriptedHandler(Func<int, HttpResponseMessage> respond) => this.respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref CallCount);
            return Task.FromResult(respond(CallCount));
        }
    }

    private sealed class StubFactory : IHttpClientFactory
    {
        private readonly HttpClient client;
        public StubFactory(HttpClient client) => this.client = client;
        public HttpClient CreateClient(string name) => client;
    }

    private static CrmService Build(ScriptedHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/api/") };
        return new CrmService(new StubFactory(http));
    }

    private static HttpResponseMessage PageJson(bool hasNext) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $$"""{"Items":[{"PotentialId":"p","Name":"x"}],"CurrentPage":1,"TotalPages":1,"PageSize":1,"TotalCount":1,"HasPrevious":false,"HasNext":{{(hasNext ? "true" : "false")}}}""",
            System.Text.Encoding.UTF8,
            "application/json")
    };

    [Fact]
    public async Task A_set_that_never_ends_fails_with_too_many_rows_not_a_retryable_error()
    {
        var handler = new ScriptedHandler(_ => PageJson(hasNext: true));
        var result = await Build(handler).ListAllAsync(search: null, includeArchived: false);

        Assert.Null(result.Items);
        Assert.True(result.TooManyRows);
        Assert.Equal(CrmService.MaxPages, handler.CallCount);
    }

    [Fact]
    public async Task A_failed_page_request_fails_without_claiming_too_many_rows()
    {
        var handler = new ScriptedHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var result = await Build(handler).ListAllAsync(search: null, includeArchived: false);

        Assert.Null(result.Items);
        Assert.False(result.TooManyRows);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task A_set_that_ends_returns_every_row()
    {
        var handler = new ScriptedHandler(_ => PageJson(hasNext: false));
        var result = await Build(handler).ListAllAsync(search: null, includeArchived: false);

        Assert.NotNull(result.Items);
        Assert.False(result.TooManyRows);
        Assert.Single(result.Items);
        Assert.Equal(1, handler.CallCount);
    }
}
