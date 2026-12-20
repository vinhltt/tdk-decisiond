using System.Buffers;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Unicode;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>What a client asked for, as it arrived. Every text in it is untrusted.</summary>
internal sealed record ForwardCall(string? Profile, string? Binding, string? Method, string? Path, BrokerPeer? Caller);

/// <summary>
/// What goes back to the client: either the upstream's answer, or an error of the broker's own when <see cref="Error"/> is
/// set. Of an upstream answer, only the status and the body are passed on. The broker writes the headers itself, because a
/// header could repeat the key as well.
/// </summary>
internal sealed record ForwardOutcome
{
    /// <summary>Broker error code; null when the upstream answered.</summary>
    public string? Error { get; init; }

    /// <summary>What the user can do about the error, where that depends on the binding.</summary>
    public string? Advice { get; init; }

    public int Status { get; init; }

    public string ContentType { get; init; } = MediaTypeNames.Application.Json;

    /// <summary>Whole seconds that the upstream asks to wait; null when it does not say.</summary>
    public long? RetryAfter { get; init; }

    public byte[] Body { get; init; } = [];

    /// <summary>The client went away, so there is nobody to answer.</summary>
    public bool ClientGone { get; init; }
}

/// <summary>
/// Turns one client call into one upstream request: looks the route up in the frozen table, checks model and budget,
/// builds the request from nothing, adds the real authentication header, and keeps the books.
/// </summary>
internal sealed class Forwarder(
    RouteTable table,
    KeyStore keys,
    UpstreamClients clients,
    IBudgetLedger ledger,
    IAuditLog audit,
    ForwardLimits limits,
    TimeProvider clock,
    string version,
    DaemonPolicy policy)
{
    private const string ClientGoneError = "client_gone";

    private readonly string _userAgent = $"tdkd-broker/{version}";
    private volatile bool _auditFailed;

    /// <param name="body">The request body as the client sends it; read only after the route was accepted.</param>
    /// <param name="declaredLength">The length the client announced, if it did.</param>
    /// <param name="clientGone">Canceled when the client closes its connection.</param>
    public async Task<ForwardOutcome> ForwardAsync(
        ForwardCall call, Stream body, long? declaredLength, CancellationToken clientGone)
    {
        // Without a record of what the keys are used for, they are not used.
        if (_auditFailed)
        {
            return Refused(BrokerErrorCodes.InternalError);
        }

        if (call.Profile is null || call.Binding is null || call.Method is null || call.Path is null)
        {
            return Record(call, default, Refused(BrokerErrorCodes.InvalidRequest), null);
        }

        var match = table.Find(call.Profile, call.Binding, call.Method, call.Path);
        if (match.Error is not null)
        {
            return Record(call, match, Refused(match.Error), null);
        }

        var binding = match.Binding!;
        var route = match.Route!;

        byte[]? content;
        try
        {
            content = declaredLength > limits.MaxRequestBytes
                ? null
                : await ReadLimitedAsync(body, limits.MaxRequestBytes, clientGone);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            return Record(call, match, new ForwardOutcome { ClientGone = true }, null);
        }

        if (content is null)
        {
            return Record(call, match, Refused(BrokerErrorCodes.RequestTooLarge), null);
        }

        var sendsBody = route.Method != HttpMethod.Get.Method;
        if (!sendsBody && content.Length > 0)
        {
            return Record(call, match, Refused(BrokerErrorCodes.InvalidRequest), null);
        }

        if (sendsBody && !ModelIsAllowed(binding, route, content))
        {
            return Record(call, match, Refused(BrokerErrorCodes.ModelNotAllowed), null);
        }

        // Counts the request before it is sent. Check and count are one step, so requests that arrive together cannot
        // all slip under the limit.
        try
        {
            if (!ledger.TryCountRequest(binding.Id, binding.Budget))
            {
                return Record(call, match, Refused(BrokerErrorCodes.BudgetExhausted), null);
            }
        }
        catch (BudgetLedgerException)
        {
            return Record(call, match, Refused(BrokerErrorCodes.InternalError), null);
        }

        using var request = new HttpRequestMessage(HttpMethod.Parse(route.Method), route.Target);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);

        // A compressed answer could not be searched for the key.
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (sendsBody)
        {
            request.Content = new ByteArrayContent(content);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeNames.Application.Json);
        }

        // Nothing the client sent besides the body is passed on, so there is no client header to strip.
        if (binding.KeySource is not null && !keys.TryAttach(binding.Id, binding.Auth.Name, request))
        {
            return Record(call, match, Refused(BrokerErrorCodes.ProfileNotUnlocked), null);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(clientGone);
        deadline.CancelAfter(limits.UpstreamTimeout);
        try
        {
            using var response = await clients.For(binding.Id).SendAsync(request, deadline.Token);
            var status = (int)response.StatusCode;
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var answer = await ReadLimitedAsync(stream, limits.MaxResponseBytes, deadline.Token);
            if (answer is null)
            {
                return Record(call, match, Refused(BrokerErrorCodes.UpstreamResponseTooLarge), status, AuditEntry.UsageUnknown);
            }

            // Known only now, so the request that crosses the token limit still went out; the next one is refused.
            var tokens = BodyInspector.ReadInputTokens(binding.Format, answer);
            if (tokens is not null)
            {
                ledger.AddInputTokens(binding.Id, tokens.Value);
            }

            var usage = tokens is null ? AuditEntry.UsageUnknown : AuditEntry.UsageReported;

            // An upstream that repeats the key, for example in an error message, must not hand it to the client.
            if (binding.KeySource is not null && (!IsPlainText(response, answer) || keys.MayBeIn(binding.Id, answer)))
            {
                CryptographicOperations.ZeroMemory(answer);
                return Record(call, match, Refused(BrokerErrorCodes.UpstreamResponseWithheld), status, usage, tokens);
            }

            var outcome = new ForwardOutcome
            {
                Status = status,
                ContentType = response.Content.Headers.ContentType?.MediaType is null or MediaTypeNames.Application.Json
                    ? MediaTypeNames.Application.Json
                    : MediaTypeNames.Application.Octet,
                RetryAfter = SecondsToWait(response),
                Body = answer,
            };
            return Record(call, match, outcome, status, usage, tokens);
        }
        catch (OperationCanceledException) when (clientGone.IsCancellationRequested)
        {
            return Record(call, match, new ForwardOutcome { ClientGone = true }, null);
        }
        catch (OperationCanceledException)
        {
            return Record(call, match, Refused(BrokerErrorCodes.UpstreamTimeout), null);
        }
        catch (HttpRequestException exception)
        {
            var isTls = exception.HttpRequestError == HttpRequestError.SecureConnectionError
                || exception.InnerException is AuthenticationException;
            var refused = isTls
                ? Refused(BrokerErrorCodes.UpstreamTlsFailed) with { Advice = AdviceOnAuthority(binding) }
                : Refused(BrokerErrorCodes.UpstreamUnreachable);
            return Record(call, match, refused, null);
        }
        catch (IOException)
        {
            return Record(call, match, Refused(BrokerErrorCodes.UpstreamUnreachable), null);
        }
    }

    private static ForwardOutcome Refused(string error) => new() { Error = error };

    /// <summary>
    /// A new Windows does not have every public authority yet. It downloads one when a program first needs it, and the attempt
    /// that failed here is such a need. The broker reads the authorities only when it starts, so it finds this one after the
    /// next start. A request in PowerShell makes Windows download it as well.
    /// </summary>
    private string? AdviceOnAuthority(UnlockedBinding binding)
    {
        if (!OperatingSystem.IsWindows() || binding.CaCertificatePem is not null)
        {
            return null;
        }

        var restart = policy.Protection == ProtectionLevel.L2
            ? $"An administrator can run 'Restart-Service {BrokerAddress.WindowsServiceName}'"
            : "The user can run 'tdkd-broker unlock' again";
        return "Windows downloads a certificate authority when it is first needed, and the broker knows only those that were there "
            + $"when it started. {restart}. If that does not help, 'Invoke-WebRequest -UseBasicParsing {binding.Origin}' in "
            + "PowerShell downloads it too, whatever it answers, and the broker has to be started again after it";
    }

    /// <summary>
    /// True when the search for the key can see everything the answer says. It cannot in a compressed body, and neither in
    /// one whose characters take two or four bytes, which is valid UTF-8 as well but full of zero bytes.
    /// </summary>
    private static bool IsPlainText(HttpResponseMessage response, byte[] answer) =>
        response.Content.Headers.ContentEncoding.All(IsIdentity)
        && response.Headers.TransferEncoding.All(coding => coding.Value.Equals("chunked", StringComparison.OrdinalIgnoreCase))
        && Utf8.IsValid(answer)
        && !answer.Contains((byte)0);

    private static bool IsIdentity(string coding) => coding.Equals("identity", StringComparison.OrdinalIgnoreCase);

    private long? SecondsToWait(HttpResponseMessage response)
    {
        var pause = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - clock.GetUtcNow(),
            _ => TimeSpan.Zero,
        };
        return pause > TimeSpan.Zero ? (long)Math.Ceiling(pause.TotalSeconds) : null;
    }

    /// <summary>
    /// A route that names its model in the path uses that one. Otherwise the body has to name exactly one model, and with
    /// an allowlist a body that cannot be read counts as a model that is not allowed.
    /// </summary>
    private static bool ModelIsAllowed(UnlockedBinding binding, UpstreamRoute route, byte[] content)
    {
        if (binding.AllowedModels is null)
        {
            return true;
        }

        if (route.FixedModel is not null)
        {
            return binding.AllowsModel(route.FixedModel);
        }

        var (lookup, model) = BodyInspector.ReadModel(content);
        return lookup == ModelLookup.Found && binding.AllowsModel(model!);
    }

    /// <summary>Returns null when the stream holds more than <paramref name="limit"/> bytes.</summary>
    private static async Task<byte[]?> ReadLimitedAsync(Stream stream, long limit, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var collected = new MemoryStream();
            while (true)
            {
                var count = await stream.ReadAsync(buffer, cancellationToken);
                if (count == 0)
                {
                    return collected.ToArray();
                }

                if (collected.Length + count > limit)
                {
                    return null;
                }

                collected.Write(buffer, 0, count);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Writes the audit entry of a call and returns its outcome. Names come from the frozen table, never from the call, so
    /// the log holds nothing a caller chose freely.
    /// </summary>
    private ForwardOutcome Record(
        ForwardCall call, RouteMatch match, ForwardOutcome outcome, int? upstreamStatus, string? usage = null, long? tokens = null)
    {
        var entry = new AuditEntry
        {
            Time = clock.GetUtcNow(),
            Event = AuditEntry.Forward,
            Profile = match.Profile,
            Binding = match.Binding?.Name,
            Method = match.Route?.Method,
            Path = match.Route?.TemplatePath,
            UpstreamStatus = upstreamStatus,
            Error = outcome.ClientGone ? ClientGoneError : outcome.Error,
            InputTokens = tokens,
            Usage = usage,
            CallerPid = call.Caller?.ProcessId,
            CallerCwd = call.Caller?.WorkingDirectory,
        };
        try
        {
            audit.Write(entry);
        }
        catch (IOException)
        {
            // This answer is already paid for, so it still goes back. Every later call is refused.
            _auditFailed = true;
        }

        return outcome;
    }
}
