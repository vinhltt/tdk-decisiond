using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// The releases page on a loopback port, with the addresses of GitHub: <c>latest</c> redirects to <c>tag/v1.0.0</c>, and the
/// files are in <c>download/v1.0.0/</c>.
/// </summary>
internal sealed class LocalReleases : IAsyncDisposable
{
    private readonly WebApplication _server;
    private readonly ConcurrentQueue<string> _requests = new();

    private LocalReleases(WebApplication server) => _server = server;

    /// <summary>The value for <c>TDKD_INSTALL_BASE_URL</c>.</summary>
    public string BaseUrl => $"{_server.Urls.Single()}/releases";

    public string? Latest { get; set; }

    /// <summary>The releases by the version they are offered as.</summary>
    public ConcurrentDictionary<string, SignedRelease> Offered { get; } = new();

    public IReadOnlyList<string> Requests => [.. _requests];

    public static async Task<LocalReleases> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var releases = new LocalReleases(builder.Build());
        releases._server.Run(releases.AnswerAsync);
        await releases._server.StartAsync();
        return releases;
    }

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    private async Task AnswerAsync(HttpContext context)
    {
        var path = context.Request.Path.Value!;
        _requests.Enqueue(path);
        if (path == "/releases/latest")
        {
            context.Response.Redirect(Latest is null ? BaseUrl : $"{BaseUrl}/tag/v{Latest}");
            return;
        }

        var parts = path.Split('/');
        if (parts is ["", "releases", "download", ['v', .. var version], var file]
            && Offered.TryGetValue(version, out var release) && release.Files.TryGetValue(file, out var content))
        {
            await context.Response.Body.WriteAsync(content, context.RequestAborted);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }
}
