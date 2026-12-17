using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

internal enum ListenerKind
{
    /// <summary>Nothing accepts connections at the socket path.</summary>
    None,

    /// <summary>A broker of this protocol version answered.</summary>
    Broker,

    /// <summary>Something accepts connections but does not answer like a broker.</summary>
    Stranger,
}

/// <param name="Status">What the listener reported; set only for <see cref="ListenerKind.Broker"/>. Its content is a claim.</param>
internal sealed record Listener(ListenerKind Kind, BrokerStatus? Status)
{
    public static Listener None { get; } = new(ListenerKind.None, null);

    public static Listener Stranger { get; } = new(ListenerKind.Stranger, null);
}

/// <summary>
/// Talks to whatever listens on the broker socket, with the two calls any local process may make. Neither carries a
/// secret, so a program that took over the socket path learns nothing from being asked.
/// </summary>
internal static class RunningBroker
{
    private const int MaxStatusBytes = 1024 * 1024;

    public static async Task<Listener> FindAsync(string socketPath, TimeSpan timeout)
    {
        var connected = false;
        using var client = CreateClient(socketPath, timeout, () => connected = true);
        try
        {
            using var request = CreateRequest(HttpMethod.Get, BrokerProtocol.StatusPath);
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.OK || !SpeaksThisProtocol(response))
            {
                return Listener.Stranger;
            }

            var status = JsonSerializer.Deserialize(
                await response.Content.ReadAsByteArrayAsync(), ContractsJsonContext.Default.BrokerStatus);
            return status is null ? Listener.Stranger : new Listener(ListenerKind.Broker, status);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            return connected ? Listener.Stranger : Listener.None;
        }
    }

    /// <summary>Asks the broker to wipe its keys and stop. Returns true when it confirmed.</summary>
    public static async Task<bool> LockAsync(string socketPath, TimeSpan timeout)
    {
        using var client = CreateClient(socketPath, timeout, () => { });
        try
        {
            using var request = CreateRequest(HttpMethod.Post, BrokerProtocol.LockPath);
            using var response = await client.SendAsync(request);
            return response.StatusCode == HttpStatusCode.NoContent && SpeaksThisProtocol(response);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Waits until nothing accepts connections at the path any more. A broker removes its socket before it stops
    /// listening, so from then on the path is free for another broker. Returns false when the timeout passes first.
    /// </summary>
    public static async Task<bool> WaitUntilFreeAsync(string socketPath, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (Accepts(socketPath))
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return true;
    }

    private static bool Accepts(string socketPath)
    {
        try
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            probe.Connect(new UnixDomainSocketEndPoint(socketPath));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static bool SpeaksThisProtocol(HttpResponseMessage response) =>
        response.Headers.TryGetValues(BrokerProtocol.VersionHeader, out var versions)
        && versions.SequenceEqual([BrokerProtocol.Version]);

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        // The host name is never resolved: every connection goes to the socket.
        var request = new HttpRequestMessage(method, $"http://tdkd-broker{path}");
        request.Headers.TryAddWithoutValidation(BrokerProtocol.VersionHeader, BrokerProtocol.Version);
        return request;
    }

    private static HttpClient CreateClient(string socketPath, TimeSpan timeout, Action onConnected)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
                    onConnected();
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new HttpClient(handler) { Timeout = timeout, MaxResponseContentBufferSize = MaxStatusBytes };
    }
}
