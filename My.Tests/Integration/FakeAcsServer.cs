using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace My.Tests.Integration;

/// <summary>
/// A localhost stand-in for Azure Communication Services Email, so tests can see exactly which messages the
/// real <c>CrmDiscussionMailer</c> sends (who, subject, body). It accepts the send call the SDK makes and
/// answers the status poll that follows. The mailer reads its settings from environment variables, so
/// <see cref="Dispose"/> puts those back.
/// </summary>
public sealed class FakeAcsServer : IDisposable
{
    public sealed record SentEmail(string Sender, string Subject, string Body, IReadOnlyList<string> To);

    private readonly HttpListener listener = new();
    private readonly ConcurrentQueue<SentEmail> sent = new();
    private readonly Task loop;
    private readonly Dictionary<string, string?> previousEnvironment = new();

    public FakeAcsServer()
    {
        var port = FreePort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        loop = Task.Run(RunAsync);

        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        SetEnvironment("ACS_SENDER_ADDRESS", "donotreply@example.com");
        SetEnvironment("ACS_CONNECTION_STRING", $"endpoint=http://127.0.0.1:{port}/;accesskey={key}");
        SetEnvironment("ACS_ENDPOINT", null);
    }

    public IReadOnlyList<SentEmail> Sent => sent.ToArray();

    public void Clear()
    {
        while (sent.TryDequeue(out _)) { }
    }

    private void SetEnvironment(string name, string? value)
    {
        previousEnvironment[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task RunAsync()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch { return; }

            try { await HandleAsync(context); }
            catch { context.Response.StatusCode = 500; }
            finally { context.Response.Close(); }
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        var path = request.Url!.AbsolutePath;

        if (request.HttpMethod == "POST" && path.EndsWith("emails:send", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
            using var document = JsonDocument.Parse(await reader.ReadToEndAsync());
            var root = document.RootElement;
            var to = root.GetProperty("recipients").GetProperty("to").EnumerateArray()
                .Select(recipient => recipient.GetProperty("address").GetString()!)
                .ToList();
            var content = root.GetProperty("content");
            sent.Enqueue(new SentEmail(
                root.GetProperty("senderAddress").GetString() ?? "",
                content.GetProperty("subject").GetString() ?? "",
                content.TryGetProperty("plainText", out var text) ? text.GetString() ?? "" : "",
                to));

            var id = Guid.NewGuid().ToString();
            response.StatusCode = 202;
            response.Headers["operation-location"] = $"http://127.0.0.1:{request.Url.Port}/emails/operations/{id}?api-version=2023-03-31";
            await Write(response, $"{{\"id\":\"{id}\",\"status\":\"Running\"}}");
            return;
        }

        if (request.HttpMethod == "GET" && path.Contains("/emails/operations/", StringComparison.OrdinalIgnoreCase))
        {
            var id = path[(path.LastIndexOf('/') + 1)..];
            response.StatusCode = 200;
            await Write(response, $"{{\"id\":\"{id}\",\"status\":\"Succeeded\"}}");
            return;
        }

        response.StatusCode = 404;
    }

    private static async Task Write(HttpListenerResponse response, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.ContentType = "application/json";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    public void Dispose()
    {
        foreach (var (name, value) in previousEnvironment)
            Environment.SetEnvironmentVariable(name, value);
        listener.Stop();
        listener.Close();
        try { loop.Wait(TimeSpan.FromSeconds(2)); } catch { /* listener closed */ }
    }
}
