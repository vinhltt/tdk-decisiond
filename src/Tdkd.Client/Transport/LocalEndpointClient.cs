using System.Net.Http.Headers;
using Tdkd.Client.Providers;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Transport;

/// <summary>
/// Calls an endpoint without a key on this machine. There is nothing to protect, so the broker is not involved and does not
/// need to be unlocked.
/// </summary>
internal sealed class LocalEndpointClient : IDisposable
{
    private const int MaxResponseBytes = 16 * 1024 * 1024;

    // A local model may have to be loaded first.
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromMinutes(3);

    private readonly HttpClient _http;

    /// <param name="origin">A loopback origin.</param>
    public LocalEndpointClient(UpstreamOrigin origin)
    {
        if (!origin.IsLoopback)
        {
            throw new ArgumentException("Only a loopback endpoint may be called without the broker", nameof(origin));
        }

        // Neither a proxy from the environment nor a redirect may carry the content to another machine.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
        {
            BaseAddress = origin.Uri,
            Timeout = ResponseTimeout,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
    }

    public void Dispose() => _http.Dispose();

    /// <exception cref="ClientException">The endpoint cannot be reached or does not answer in time.</exception>
    public async Task<UpstreamResponse> SendAsync(UpstreamRequest upstream, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(new HttpMethod(upstream.Method), upstream.Path)
            {
                Content = new ReadOnlyMemoryContent(upstream.Body)
                {
                    Headers = { ContentType = new MediaTypeHeaderValue("application/json") },
                },
            };
            using var response = await _http.SendAsync(request, cancellationToken);
            return new UpstreamResponse(
                (int)response.StatusCode,
                await response.Content.ReadAsByteArrayAsync(cancellationToken),
                response.Headers.RetryAfter?.Delta);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failed("does not answer in time", exception);
        }
        catch (HttpRequestException exception)
        {
            throw Failed("cannot be reached or broke off the connection", exception);
        }
    }

    private ClientException Failed(string problem, Exception cause) => new(
        ExitCodes.UpstreamFailed,
        $"the local endpoint {_http.BaseAddress!.GetLeftPart(UriPartial.Authority)} {problem}. Ask the user whether it is running",
        cause);
}
