using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;

namespace Tdkd.TestSupport.Upstream;

/// <param name="Target">Path and query exactly as they arrived, without decoding or normalizing.</param>
public sealed record RecordedRequest(
    string Method, string Target, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string BodyText => Encoding.UTF8.GetString(Body);
}

public sealed record FakeResponse(int Status, string Body)
{
    /// <summary>Added to the response; may replace the default JSON content type.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>Sent instead of <see cref="Body"/> when set, for an answer that is not text.</summary>
    public byte[]? BinaryBody { get; init; }

    /// <summary>Time before the response starts, to provoke timeouts.</summary>
    public TimeSpan Delay { get; init; }
}

/// <summary>A provider on a loopback port that records every request and answers what the test tells it to.</summary>
public sealed class FakeUpstream : IAsyncDisposable
{
    private readonly WebApplication _server;
    private readonly ConcurrentQueue<RecordedRequest> _requests = new();

    private FakeUpstream(WebApplication server) => _server = server;

    /// <summary>For example <c>http://127.0.0.1:41234</c>, without a trailing slash.</summary>
    public string Origin => _server.Urls.Single();

    public IReadOnlyList<RecordedRequest> Requests => [.. _requests];

    /// <summary>Decides the answer for each request. It may be called from several requests at once.</summary>
    public Func<RecordedRequest, FakeResponse> Respond { get; set; } = _ => new FakeResponse(200, "{}");

    /// <param name="certificate">Serves TLS with this certificate; plain HTTP when null.</param>
    /// <param name="intermediates">Sent together with the certificate.</param>
    public static async Task<FakeUpstream> StartAsync(
        X509Certificate2? certificate = null, X509Certificate2Collection? intermediates = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (certificate is not null)
            {
                // Offline, because the server would otherwise download what is missing in the chain, and send it.
                var context = SslStreamCertificateContext.Create(certificate, intermediates, offline: true);
                listen.UseHttps(new TlsHandshakeCallbackOptions
                {
                    OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions { ServerCertificateContext = context }),
                });
            }
        }));

        var upstream = new FakeUpstream(builder.Build());
        upstream._server.Run(upstream.HandleAsync);
        await upstream._server.StartAsync();
        return upstream;
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private async Task HandleAsync(HttpContext context)
    {
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted);
        var request = new RecordedRequest(
            context.Request.Method,
            context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget,
            context.Request.Headers.ToDictionary(
                header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            body.ToArray());
        _requests.Enqueue(request);

        var response = Respond(request);
        await Task.Delay(response.Delay, context.RequestAborted);
        context.Response.StatusCode = response.Status;
        context.Response.ContentType = "application/json";
        foreach (var (name, value) in response.Headers)
        {
            context.Response.Headers[name] = value;
        }

        await context.Response.Body.WriteAsync(
            response.BinaryBody ?? Encoding.UTF8.GetBytes(response.Body), context.RequestAborted);
    }
}
