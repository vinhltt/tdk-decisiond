using System.Net;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

internal enum ListenerKind
{
    /// <summary>The system says that no program listens at the address. See <see cref="IBrokerChannel.MayHideBroker"/>.</summary>
    None,

    /// <summary>A broker of this protocol version answered.</summary>
    Broker,

    /// <summary>Something accepts connections but does not answer like a broker.</summary>
    Stranger,

    /// <summary>Nobody can tell what is there, because it does not answer. It may be a broker that hangs and holds keys.</summary>
    Silent,
}

/// <param name="Status">What the listener reported; set only for <see cref="ListenerKind.Broker"/>. Its content is a claim.</param>
/// <param name="Problem">Why the listener could not even be asked, where the system gave a reason.</param>
internal sealed record Listener(ListenerKind Kind, BrokerStatus? Status = null, string? Problem = null)
{
    public static Listener None { get; } = new(ListenerKind.None);

    public static Listener Stranger { get; } = new(ListenerKind.Stranger);
}

/// <summary>What became of a broker that was asked to wipe its keys and stop.</summary>
internal enum StopOutcome
{
    /// <summary>Its keys are wiped, and nothing listens at its address any more.</summary>
    Stopped,

    /// <summary>
    /// Nothing listens at its address any more, and nobody can tell why. It may have stopped, or it has lost the file of its
    /// socket and goes on until it notices. On macOS it may also hang; see <see cref="IBrokerChannel.MayHideBroker"/>.
    /// </summary>
    Unconfirmed,

    /// <summary>It refused, gave no answer in time, or keeps its address.</summary>
    GoesOn,
}

/// <summary>
/// Talks to whatever listens at the address of the broker, with the two calls any local process may make. Neither carries a
/// secret, so a program that took over the address learns nothing from being asked.
/// </summary>
internal static class RunningBroker
{
    private const int MaxStatusBytes = 1024 * 1024;

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// How a user ends a broker that does not listen to anybody. It has to be killed, because a process that hangs handles no
    /// other signal, and its keys go with its memory.
    /// </summary>
    public static string HowToEnd { get; } = OperatingSystem.IsWindows()
        ? "To end it and wipe its keys, run this in PowerShell: Stop-Process -Force -Name tdkd-broker"
        : "To end it and wipe its keys, run: pkill -KILL -u \"$USER\" -x tdkd-broker";

    /// <summary>
    /// What to add wherever the user reads that no broker answers: nothing when the system leaves no doubt about it.
    /// </summary>
    public static string DoubtAbout(IBrokerChannel channel) => channel.MayHideBroker
        ? $" On macOS, a broker of yours that hangs can look the same, and it still holds its keys. {HowToEnd}"
        : "";

    /// <remarks>
    /// A broker that is ending closes connections without an answer. So a listener that does this is asked again, until nobody
    /// listens any more or the next broker answers.
    /// </remarks>
    public static async Task<Listener> FindAsync(IBrokerChannel channel, TimeSpan timeout)
    {
        // Only the system can say that nobody listens. Whatever else goes wrong, something may be there.
        var nobodyListens = false;
        using var client = CreateClient(channel, timeout, () => nobodyListens = true);
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            while (true)
            {
                try
                {
                    return await AskForStatusAsync(client, deadline.Token);
                }
                catch (HttpRequestException) when (nobodyListens)
                {
                    return Listener.None;
                }
                catch (HttpRequestException exception) when (IsLostAnswer(exception))
                {
                    await Task.Delay(Pause, deadline.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return new Listener(ListenerKind.Silent);
        }
        catch (HttpRequestException exception) when (exception.InnerException is BrokerChannelException problem)
        {
            return new Listener(ListenerKind.Silent, Problem: problem.Message);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return Listener.Stranger;
        }
    }

    /// <summary>Asks the broker to wipe its keys and stop, and waits until nothing listens at its address any more.</summary>
    /// <remarks>
    /// The broker can stop without the caller hearing that it will: a pipe of Windows drops what its client has not read yet
    /// when the server closes it, and a broker waits only a moment for its caller to read, or not at all when it is of an earlier
    /// version. So a lost answer means neither yes nor no, and the address decides. A broker that stops gives it up only after
    /// its keys are wiped and no request uses one any more. Where nothing but its end can free the address, a free one is
    /// therefore as good as the answer.
    /// </remarks>
    public static async Task<StopOutcome> StopAsync(IBrokerChannel channel, TimeSpan timeout) =>
        (await StopAsync(channel, timeout, wantsStatus: false)).Outcome;

    /// <summary>The same for a broker that takes over and goes on counting where the other one stops.</summary>
    /// <returns>
    /// The last status has everything that was counted. It is a claim like every other status. Null when the broker did not send
    /// one, because it is of an older version or its answer was lost.
    /// </returns>
    public static Task<(StopOutcome Outcome, BrokerStatus? LastStatus)> TakeOverAsync(IBrokerChannel channel, TimeSpan timeout) =>
        StopAsync(channel, timeout, wantsStatus: true);

    private static async Task<(StopOutcome Outcome, BrokerStatus? LastStatus)> StopAsync(
        IBrokerChannel channel, TimeSpan timeout, bool wantsStatus)
    {
        var (outcome, status) = await AskToStopAsync(channel, timeout, wantsStatus);
        return outcome != StopOutcome.GoesOn && await WaitUntilFreeAsync(channel, timeout)
            ? (outcome, status)
            : (StopOutcome.GoesOn, status);
    }

    private static async Task<Listener> AskForStatusAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, BrokerProtocol.StatusPath);
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK || !SpeaksThisProtocol(response))
        {
            return Listener.Stranger;
        }

        return await ReadStatusAsync(response, cancellationToken) is { } status
            ? new Listener(ListenerKind.Broker, status)
            : Listener.Stranger;
    }

    /// <returns>Null when a part is missing.</returns>
    /// <exception cref="JsonException">The content is something else.</exception>
    private static async Task<BrokerStatus?> ReadStatusAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = JsonSerializer.Deserialize(
            await response.Content.ReadAsByteArrayAsync(cancellationToken), ContractsJsonContext.Default.BrokerStatus);
        return status is not null && IsComplete(status) ? status : null;
    }

    /// <returns>What becomes of the broker, provided that its address gets free.</returns>
    private static async Task<(StopOutcome Outcome, BrokerStatus? LastStatus)> AskToStopAsync(
        IBrokerChannel channel, TimeSpan timeout, bool wantsStatus)
    {
        var nobodyListens = false;
        using var client = CreateClient(channel, timeout, () => nobodyListens = true);
        try
        {
            using var request = CreateRequest(HttpMethod.Post, BrokerProtocol.LockPath);
            if (wantsStatus)
            {
                request.Headers.TryAddWithoutValidation(BrokerProtocol.FinalStatusHeader, "1");
            }

            using var response = await client.SendAsync(request);
            if (!SpeaksThisProtocol(response))
            {
                return (StopOutcome.GoesOn, null);
            }

            return response.StatusCode switch
            {
                HttpStatusCode.NoContent => (StopOutcome.Stopped, null),
                HttpStatusCode.OK when wantsStatus => (StopOutcome.Stopped, await ReadStatusAsync(response, CancellationToken.None)),
                _ => (StopOutcome.GoesOn, null),
            };
        }
        catch (Exception exception) when (exception is OperationCanceledException or JsonException)
        {
            return (StopOutcome.GoesOn, null);
        }
        catch (HttpRequestException exception) when (nobodyListens || IsLostAnswer(exception))
        {
            return (channel.CanReplaceListener ? StopOutcome.Unconfirmed : StopOutcome.Stopped, null);
        }
        catch (HttpRequestException)
        {
            return (StopOutcome.GoesOn, null);
        }
    }

    /// <summary>True when the connection ended before the whole answer was read, whatever the answer would have been.</summary>
    private static bool IsLostAnswer(HttpRequestException exception) =>
        exception.HttpRequestError is HttpRequestError.ResponseEnded or HttpRequestError.Unknown;

    /// <summary>
    /// Waits until nothing listens at the address any more. A broker that was told to stop gives its address up only when no
    /// request uses a key any more. Returns false when that takes too long.
    /// </summary>
    /// <remarks>The broker has <see cref="BrokerDaemon.DrainTime"/> for that, so it gets that long on top.</remarks>
    private static async Task<bool> WaitUntilFreeAsync(IBrokerChannel channel, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout + BrokerDaemon.DrainTime);
        try
        {
            while (await AcceptsAsync(channel, deadline.Token))
            {
                await Task.Delay(Pause, deadline.Token);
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
        catch (Exception exception) when (exception is UntrustedListenerException or BrokerChannelException)
        {
            return true;
        }
    }

    /// <summary>The serializer checks the members of an object, but a list may still hold nothing where an object belongs.</summary>
    private static bool IsComplete(BrokerStatus status) =>
        status.Profiles.All(profile => profile is not null && profile.Bindings.All(binding => binding is not null));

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

    /// <param name="onNobody">Called when the system says that nobody listens.</param>
    private static HttpClient CreateClient(IBrokerChannel channel, TimeSpan timeout, Action onNobody)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = timeout,
            ConnectCallback = async (_, cancellationToken) =>
            {
                if (await channel.ConnectAsync(cancellationToken) is { } connection)
                {
                    return connection;
                }

                onNobody();
                throw new IOException("Nothing listens at the address of the broker");
            },
        };
        return new HttpClient(handler) { Timeout = timeout, MaxResponseContentBufferSize = MaxStatusBytes };
    }
}
