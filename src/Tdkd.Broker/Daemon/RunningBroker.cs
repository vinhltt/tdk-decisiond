using System.Net;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

internal enum ListenerKind
{
    /// <summary>Nothing accepts connections at the address.</summary>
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
/// Talks to whatever listens at the address of the broker, with the two calls any local process may make. Neither carries a
/// secret, so a program that took over the address learns nothing from being asked.
/// </summary>
internal static class RunningBroker
{
    private const int MaxStatusBytes = 1024 * 1024;

    public static async Task<Listener> FindAsync(IBrokerChannel channel, TimeSpan timeout)
    {
        var somethingListens = false;
        using var client = CreateClient(channel, timeout, () => somethingListens = true);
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
        catch (OperationCanceledException)
        {
            // An address where nothing listens fails at once, so something is there and does not answer.
            return Listener.Stranger;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException)
        {
            return somethingListens ? Listener.Stranger : Listener.None;
        }
    }

    /// <summary>Asks the broker to wipe its keys and stop. Returns true when it confirmed.</summary>
    public static async Task<bool> LockAsync(IBrokerChannel channel, TimeSpan timeout)
    {
        using var client = CreateClient(channel, timeout, () => { });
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
    /// Waits until nothing accepts connections at the address any more. A broker gives its address up before it stops
    /// listening, so from then on the address is free for another broker. Returns false when the timeout passes first.
    /// </summary>
    /// <remarks>
    /// Where the address stays with its listener, a broker has it until its last request has ended, so it gets that long on top.
    /// </remarks>
    public static async Task<bool> WaitUntilFreeAsync(IBrokerChannel channel, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(
            channel.CanReplaceListener ? timeout : timeout + BrokerDaemon.DrainTime);
        try
        {
            while (await AcceptsAsync(channel, deadline.Token))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<bool> AcceptsAsync(IBrokerChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await channel.ConnectAsync(cancellationToken);
            return connection is not null;
        }
        catch (UntrustedListenerException)
        {
            return true;
        }
    }

    private static bool SpeaksThisProtocol(HttpResponseMessage response) =>
        response.Headers.TryGetValues(BrokerProtocol.VersionHeader, out var versions)
        && versions.SequenceEqual([BrokerProtocol.Version]);

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        // The host name is never resolved: every connection goes through the channel.
        var request = new HttpRequestMessage(method, $"http://tdkd-broker{path}");
        request.Headers.TryAddWithoutValidation(BrokerProtocol.VersionHeader, BrokerProtocol.Version);
        return request;
    }

    /// <param name="onListener">Called when something listens, also when it is not asked anything.</param>
    private static HttpClient CreateClient(IBrokerChannel channel, TimeSpan timeout, Action onListener)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = timeout,
            ConnectCallback = async (_, cancellationToken) =>
            {
                try
                {
                    var connection = await channel.ConnectAsync(cancellationToken)
                        ?? throw new IOException("Nothing listens at the address of the broker");
                    onListener();
                    return connection;
                }
                catch (UntrustedListenerException)
                {
                    onListener();
                    throw;
                }
            },
        };
        return new HttpClient(handler) { Timeout = timeout, MaxResponseContentBufferSize = MaxStatusBytes };
    }
}
