using System.Net.Http.Headers;
using System.Text.Json;
using Tdkd.Client.Providers;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Transport;

/// <param name="Address">Where the broker was found. Its level is known from the listener, not from what the broker says.</param>
internal sealed record ConnectedBroker(BrokerAddress Address, BrokerStatus Status);

/// <summary>Speaks the broker protocol and turns every failure into an exit code and an instruction.</summary>
internal sealed class BrokerClient : IDisposable
{
    private const int MaxResponseBytes = 16 * 1024 * 1024;

    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(5);

    // Longer than a broker waits for an upstream, so that the broker's own answer normally arrives first.
    private static readonly TimeSpan ForwardTimeout = TimeSpan.FromMinutes(3);

    // When the user unlocks another profile, a new broker replaces the running one and the socket is gone for a moment. A
    // client that was talking to a broker waits for the new one; a client that found none only looks twice.
    private static readonly TimeSpan[] WaitsForFirstContact = [TimeSpan.FromMilliseconds(250)];

    private static readonly TimeSpan[] WaitsForNewBroker =
        [.. new[] { 100, 200, 400, 800, 1000 }.Select(milliseconds => TimeSpan.FromMilliseconds(milliseconds))];

    private readonly IReadOnlyList<BrokerAddress> _candidates;
    private readonly IBrokerTransport _transport;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly bool _hasService;
    private readonly OsFamily _os;
    private readonly HttpClient _http;
    private BrokerAddress? _connected;

    public BrokerClient(ClientContext context)
    {
        _candidates = context.BrokerAddresses;
        _transport = context.Transport;
        _delay = context.Delay;
        _hasService = context.HasService;
        _os = context.User.Os;
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectCallback = (_, cancellationToken) => ConnectAsync(cancellationToken),
        })
        {
            // HTTP needs a host name, but the connection always goes to the broker's address.
            BaseAddress = new Uri("http://localhost"),
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
    }

    /// <summary>What to tell the user about the broker that answered.</summary>
    public BrokerGuidance Guidance => new(_connected?.Level ?? ProtectionLevel.L1, _os);

    public void Dispose() => _http.Dispose();

    /// <exception cref="BrokerNotRunningException">No broker listens.</exception>
    /// <exception cref="ClientException">The listener is not a broker this client can use.</exception>
    public async Task<ConnectedBroker> GetStatusAsync(CancellationToken cancellationToken)
    {
        var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, BrokerProtocol.StatusPath),
            StatusTimeout,
            () => NotRunning(": something listens on its socket but does not answer", IsConnectedToService),
            cancellationToken);
        if (response.Status != 200)
        {
            throw Mismatch();
        }

        try
        {
            var status = JsonSerializer.Deserialize(response.Body, ContractsJsonContext.Default.BrokerStatus);
            return new ConnectedBroker(_connected!, status ?? throw Mismatch());
        }
        catch (JsonException)
        {
            throw Mismatch();
        }
    }

    /// <summary>Sends one upstream call through the broker, which adds the key.</summary>
    /// <exception cref="ClientException">The broker refused or could not complete the call.</exception>
    public Task<UpstreamResponse> ForwardAsync(
        string profile, string binding, UpstreamRequest upstream, CancellationToken cancellationToken) =>
        SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath)
            {
                Headers =
                {
                    { BrokerProtocol.ProfileHeader, profile },
                    { BrokerProtocol.BindingHeader, binding },
                    { BrokerProtocol.UpstreamMethodHeader, upstream.Method },
                    { BrokerProtocol.UpstreamPathHeader, upstream.Path },
                },
                Content = new ReadOnlyMemoryContent(upstream.Body)
                {
                    Headers = { ContentType = new MediaTypeHeaderValue("application/json") },
                },
            },
            ForwardTimeout,
            () => new ClientException(ExitCodes.UpstreamFailed, "the broker got no answer from the upstream in time"),
            cancellationToken,
            (profile, binding));

    private async ValueTask<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        var problems = "";
        var isServiceSilent = false;
        foreach (var address in _connected is { } known ? [known] : _candidates)
        {
            var result = await _transport.ConnectAsync(address, cancellationToken);
            if (result.Stream is { } stream)
            {
                _connected = address;
                return stream;
            }

            problems += result.Problem is { } problem ? $" ({problem})" : "";

            // A service that is closed to this user runs, so it need not be started again.
            isServiceSilent |= address.Level == ProtectionLevel.L2 && !result.IsClosedToUser;
        }

        throw NotRunning(problems, isServiceSilent);
    }

    private bool IsConnectedToService => _connected?.Level == ProtectionLevel.L2;

    private BrokerNotRunningException NotRunning(string detail, bool isServiceExpected) =>
        _hasService && isServiceExpected
            ? BrokerNotRunningException.ForService(detail, _os)
            : new BrokerNotRunningException(detail);

    private async Task<UpstreamResponse> SendAsync(
        Func<HttpRequestMessage> createRequest,
        TimeSpan timeout,
        Func<ClientException> onTimeout,
        CancellationToken cancellationToken,
        (string Profile, string Binding)? target = null)
    {
        for (var failures = 0; ; failures++)
        {
            BrokerNotRunningException lost;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                using var request = createRequest();
                request.Headers.Add(BrokerProtocol.VersionHeader, BrokerProtocol.Version);
                using var response = await _http.SendAsync(request, limit.Token);
                return await ReadAsync(response, target, limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw onTimeout();
            }
            catch (HttpRequestException exception)
            {
                lost = LostConnection(exception);
            }

            var waits = _connected is null ? WaitsForFirstContact : WaitsForNewBroker;
            if (failures >= waits.Length)
            {
                throw lost;
            }

            await _delay(waits[failures], cancellationToken);
        }
    }

    /// <summary>Returns the failure when trying again can help, and throws when it cannot.</summary>
    private BrokerNotRunningException LostConnection(HttpRequestException exception) => exception switch
    {
        { InnerException: BrokerNotRunningException absent } => absent,
        { InnerException: ClientException refused } => throw refused,
        { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => throw new ClientException(
            ExitCodes.UpstreamFailed, $"the response is larger than {MaxResponseBytes / (1024 * 1024)} MiB", exception),
        { HttpRequestError: HttpRequestError.InvalidResponse } => throw Mismatch(),
        _ => NotRunning(": it closed the connection", IsConnectedToService),
    };

    private async Task<UpstreamResponse> ReadAsync(
        HttpResponseMessage response, (string Profile, string Binding)? target, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (HeaderOf(response, BrokerProtocol.VersionHeader) != BrokerProtocol.Version)
        {
            throw Mismatch();
        }

        // Only this header tells a refusal by the broker from an upstream response with the same status.
        if (HeaderOf(response, BrokerProtocol.ErrorHeader) is { } code)
        {
            throw BrokerRefusal(code, MessageOf(body), target);
        }

        return new UpstreamResponse((int)response.StatusCode, body, RetryAfterOf(response));
    }

    private static string? HeaderOf(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(',', values) : null;

    private static string? MessageOf(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize(body, ContractsJsonContext.Default.BrokerError)?.Message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - DateTimeOffset.UtcNow,
        _ => null,
    };

    private ClientException BrokerRefusal(string code, string? message, (string Profile, string Binding)? target)
    {
        var exitCode = BrokerErrorCodes.Find(code)?.ExitCode ?? ExitCodes.InternalError;
        if (exitCode == ExitCodes.ProtocolMismatch)
        {
            return Mismatch();
        }

        var problem = $"the broker refused the request: {SafeText.OneLine(message ?? code).TrimEnd('.')} ({SafeText.OneLine(code)})";
        var advice = (exitCode, target) switch
        {
            (ExitCodes.ProfileNotUnlocked, var (profile, _)) => $". {Guidance.OfferProfile(profile)}",
            (ExitCodes.BudgetExhausted, var (profile, binding)) => $". {Guidance.StopOnBudget(profile, binding)}",
            _ => "",
        };
        return new ClientException(exitCode, problem + advice);
    }

    private ClientException Mismatch() => new(
        ExitCodes.ProtocolMismatch,
        $"the program on the broker's socket does not speak this version of the protocol. {Guidance.InstallSameVersion()}");
}
