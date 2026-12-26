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

    // When the user unlocks another profile, a new broker replaces the running one and the socket is gone for a moment. A
    // client that was talking to a broker waits for the new one; a client that found none only looks twice.
    private static readonly TimeSpan[] WaitsForFirstContact = [TimeSpan.FromMilliseconds(250)];

    private static readonly TimeSpan[] WaitsForNewBroker =
        [.. new[] { 100, 200, 400, 800, 1000 }.Select(milliseconds => TimeSpan.FromMilliseconds(milliseconds))];

    private readonly ClientContext _context;
    private readonly IReadOnlyList<BrokerAddress> _candidates;
    private readonly IBrokerTransport _transport;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly bool _hasService;
    private readonly OsFamily _os;
    private readonly HttpClient _http;
    private BrokerAddress? _connected;

    /// <summary>Whether the last attempt ended before it had a connection, so that nothing of it was sent.</summary>
    private bool _foundNoBroker;

    private bool _hasForwardedAgain;

    public BrokerClient(ClientContext context)
    {
        _context = context;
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
            ConnectCallback = async (_, cancellationToken) =>
            {
                _foundNoBroker = true;
                var stream = await ConnectAsync(cancellationToken);
                _foundNoBroker = false;
                return stream;
            },
        })
        {
            // HTTP needs a host name, but the connection always goes to the broker's address.
            BaseAddress = new Uri("http://localhost"),
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
    }

    /// <summary>Longer than a broker waits for an upstream, so that the broker's own answer normally arrives first.</summary>
    public TimeSpan ForwardTimeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Runs before a call is sent a second time, for example to wait for its turn. A failure keeps it from being sent.</summary>
    public Func<CancellationToken, Task> BeforeSendingAgainAsync { get; init; } = _ => Task.CompletedTask;

    /// <summary>What to tell the user about the broker that answered.</summary>
    public BrokerGuidance Guidance => new(_connected?.Level ?? ProtectionLevel.L1, _os);

    public void Dispose() => _http.Dispose();

    /// <summary>
    /// Returns a client for one of several questions that are asked at the same time. It talks to the same broker, but it knows by
    /// itself what happened to its own question.
    /// </summary>
    public BrokerClient ForQuestion(Func<CancellationToken, Task> beforeSendingAgainAsync) => new(_context)
    {
        ForwardTimeout = ForwardTimeout,
        BeforeSendingAgainAsync = beforeSendingAgainAsync,
        _connected = _connected,
    };

    /// <exception cref="BrokerNotRunningException">No broker listens.</exception>
    /// <exception cref="ClientException">The listener is not a broker this client can use.</exception>
    public Task<ConnectedBroker> GetStatusAsync(CancellationToken cancellationToken) => GetStatusAsync(0, cancellationToken);

    /// <param name="failures">See <see cref="SendAsync"/>.</param>
    private async Task<ConnectedBroker> GetStatusAsync(int failures, CancellationToken cancellationToken)
    {
        var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, BrokerProtocol.StatusPath),
            StatusTimeout,
            () => NotRunning(": something listens on its socket but does not answer", IsConnectedToService),
            cancellationToken,
            failures: failures);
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
    /// <remarks>
    /// When a broker ends without an answer, the provider may already work on the call and charge it. So this client sends a
    /// call a second time only once, however many brokers come and go meanwhile.
    /// </remarks>
    /// <param name="window">No call is sent again after its end. The caller checks it before the first time.</param>
    /// <exception cref="ClientException">The broker refused or could not complete the call.</exception>
    public async Task<UpstreamResponse> ForwardAsync(
        string profile, string binding, UpstreamRequest upstream, SendWindow window, CancellationToken cancellationToken)
    {
        BrokerNotRunningException lost;
        try
        {
            return await ForwardOnceAsync(profile, binding, upstream, window, cancellationToken);
        }
        catch (BrokerNotRunningException exception) when (!_foundNoBroker && !_hasForwardedAgain && window.IsOpen)
        {
            _hasForwardedAgain = true;
            lost = exception;
        }

        // A broker that is stopping still takes connections and closes them, and the only other attempt would be lost on it. It
        // reports no status any more, so whoever does is the next broker.
        await _delay(WaitsForNewBroker[0], cancellationToken);
        await GetStatusAsync(failures: 1, cancellationToken);
        await BeforeSendingAgainAsync(cancellationToken);
        return window.IsOpen ? await ForwardOnceAsync(profile, binding, upstream, window, cancellationToken) : throw lost;
    }

    private Task<UpstreamResponse> ForwardOnceAsync(
        string profile, string binding, UpstreamRequest upstream, SendWindow window, CancellationToken cancellationToken) =>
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
            () => new ClientException(
                ExitCodes.UpstreamFailed,
                "the broker did not answer in time: either the broker hangs or the upstream is slow. The question may still cost "
                + "money")
            {
                Kind = FailureKind.BrokerUnusable,
                Advice = "Try again later",
            },
            cancellationToken,
            new ForwardTarget(profile, binding, window));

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

    /// <param name="target">
    /// Set for a call that a provider may charge. Such a call is repeated here only as long as no broker was found for it.
    /// </param>
    /// <param name="failures">How many attempts have failed before, which shortens the time to wait for a new broker.</param>
    private async Task<UpstreamResponse> SendAsync(
        Func<HttpRequestMessage> createRequest,
        TimeSpan timeout,
        Func<ClientException> onTimeout,
        CancellationToken cancellationToken,
        ForwardTarget? target = null,
        int failures = 0)
    {
        for (; ; failures++)
        {
            BrokerNotRunningException lost;
            _foundNoBroker = false;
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
            if (failures >= waits.Length || (target is not null && !_foundNoBroker))
            {
                throw lost;
            }

            await _delay(waits[failures], cancellationToken);
            if (target is { Window.IsOpen: false })
            {
                throw lost;
            }
        }
    }

    /// <summary>Returns the failure when trying again can help, and throws when it cannot.</summary>
    private BrokerNotRunningException LostConnection(HttpRequestException exception) => exception switch
    {
        { InnerException: BrokerNotRunningException absent } => absent,
        { InnerException: ClientException refused } => throw refused,
        { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => throw new ClientException(
            ExitCodes.UpstreamFailed, $"the response is larger than {MaxResponseBytes / (1024 * 1024)} MiB", exception)
        {
            Kind = FailureKind.UnusableAnswer,
        },
        { HttpRequestError: HttpRequestError.InvalidResponse } => throw Mismatch(),
        _ => NotRunning(": it closed the connection", IsConnectedToService),
    };

    private async Task<UpstreamResponse> ReadAsync(
        HttpResponseMessage response, ForwardTarget? target, CancellationToken cancellationToken)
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

    private ClientException BrokerRefusal(string code, string? message, ForwardTarget? target)
    {
        var exitCode = BrokerErrorCodes.Find(code)?.ExitCode ?? ExitCodes.InternalError;
        if (exitCode == ExitCodes.ProtocolMismatch)
        {
            return Mismatch();
        }

        var problem = $"the broker refused the request: {SafeText.OneLine(message ?? code).TrimEnd('.')} ({SafeText.OneLine(code)})";
        var advice = (exitCode, target) switch
        {
            (ExitCodes.ProfileNotUnlocked, { } call) => Guidance.OfferProfile(call.Profile),
            (ExitCodes.BudgetExhausted, { } call) => Guidance.StopOnBudget(call.Profile, call.Binding),
            _ => null,
        };
        return new ClientException(exitCode, problem) { Kind = FailureKind.BrokerError, BrokerCode = code, Advice = advice };
    }

    private ClientException Mismatch() => new(
        ExitCodes.ProtocolMismatch,
        "the program on the broker's socket does not speak this version of the protocol")
    {
        Kind = FailureKind.BrokerUnusable,
        Advice = Guidance.InstallSameVersion(),
    };

    /// <summary>Whom a call is for, and until when it may be sent.</summary>
    private sealed record ForwardTarget(string Profile, string Binding, SendWindow Window);
}
