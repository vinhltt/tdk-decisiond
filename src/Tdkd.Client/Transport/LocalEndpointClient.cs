using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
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
    /// <exception cref="ArgumentException">The origin is another machine, or a name that could be one.</exception>
    public LocalEndpointClient(UpstreamOrigin origin)
    {
        var addresses = LoopbackAddressesOf(origin.Uri.Host);
        if (addresses.Length == 0)
        {
            throw new ArgumentException("Only a loopback endpoint may be called without the broker", nameof(origin));
        }

        // Neither a proxy from the environment, nor a redirect, nor a DNS server may carry the content to another machine.
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectCallback = (_, cancellationToken) => ConnectAsync(addresses, origin.Uri.Port, cancellationToken),
        })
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
            throw Failed("does not answer in time", FailureKind.EndpointTimeout, exception);
        }
        catch (HttpRequestException exception)
        {
            throw Failed("cannot be reached or broke off the connection", FailureKind.EndpointUnreachable, exception);
        }
    }

    /// <summary>
    /// Returns the addresses of this machine that the host stands for, and none for any other host. The name localhost is not
    /// looked up: where the hosts file has no entry for it, the system asks a DNS server, which can answer with any machine.
    /// </summary>
    private static IPAddress[] LoopbackAddressesOf(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? [IPAddress.Loopback, IPAddress.IPv6Loopback]
        : IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address) ? [address]
        : [];

    /// <summary>Connects to the first address where a program listens.</summary>
    private static async ValueTask<Stream> ConnectAsync(IPAddress[] addresses, int port, CancellationToken cancellationToken)
    {
        for (var index = 0; ; index++)
        {
            var socket = new Socket(addresses[index].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses[index], port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) when (index < addresses.Length - 1)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    private ClientException Failed(string problem, FailureKind kind, Exception cause) => new(
        ExitCodes.UpstreamFailed,
        $"the local endpoint {_http.BaseAddress!.GetLeftPart(UriPartial.Authority)} {problem}. Ask the user whether it is running",
        cause)
    {
        Kind = kind,
    };
}
