using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Unicode;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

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

    /// <summary>
    /// The keys were wiped before there was an answer to pass on. The client gets none, so that it asks again and finds the next
    /// broker, or that there is none.
    /// </summary>
    public bool KeysWiped { get; init; }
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
    // Only for the audit log: in both cases there is no answer that could carry an error code.
    private const string ClientGoneError = "client_gone";
    private const string KeysWipedError = "keys_wiped";

    private const string LimitResetHeader = "X-RateLimit-Reset";

    private readonly string _userAgent = $"tdkd-broker/{version}";
    private volatile bool _auditFailed;

    /// <param name="body">The request body as the client sends it; read only after the route was accepted.</param>
    /// <param name="declaredLength">The length the client announced, if it did.</param>
    /// <param name="clientGone">Canceled when the client closes its connection.</param>
    /// <param name="keyUse">Whether the keys may still be used. Whatever still waits when that is over ends at once.</param>
    /// <remarks>
    /// With a token limit, this reads the answer to its end even for a client that is gone, because nothing else says what the
    /// request cost. Otherwise a client could use any number of tokens by leaving early. It returns only after that, so whoever
    /// waits for it knows that nothing goes on behind it.
    /// </remarks>
    public async Task<ForwardOutcome> ForwardAsync(
        ForwardCall call, Stream body, long? declaredLength, CancellationToken clientGone, KeyUse keyUse)
    {
        // Without a record of what the keys are used for, they are not used.
        if (_auditFailed)
        {
            return Refused(BrokerErrorCodes.InternalError);
        }

        if (call.Profile is null || call.Binding is null || call.Method is null || call.Path is null)
        {
            return Record(call, default, Refused(BrokerErrorCodes.InvalidRequest));
        }

        var match = table.Find(call.Profile, call.Binding, call.Method, call.Path);
        if (match.Error is not null)
        {
            return Record(call, match, Refused(match.Error));
        }

        var binding = match.Binding!;
        var route = match.Route!;
        string? model = null;

        byte[]? content;
        using var noRequest = CancellationTokenSource.CreateLinkedTokenSource(clientGone, keyUse.Ended);
        try
        {
            content = declaredLength > limits.MaxRequestBytes
                ? null
                : await BodyReader.ReadAsync(body, limits.MaxRequestBytes, ArrayPool<byte>.Shared, noRequest.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            return Finish(new ForwardOutcome { ClientGone = true });
        }

        if (content is null)
        {
            return Record(call, match, Refused(BrokerErrorCodes.RequestTooLarge));
        }

        var sendsBody = route.Method != HttpMethod.Get.Method;
        if (!sendsBody && content.Length > 0)
        {
            return Record(call, match, Refused(BrokerErrorCodes.InvalidRequest));
        }

        if (sendsBody)
        {
            model = RequestedModel(route, content);
            if (!ModelIsAllowed(binding, model, content))
            {
                return Record(call, match, Refused(BrokerErrorCodes.ModelNotAllowed), model);
            }
        }

        // Counts the request before it is sent. Check and count are one step, so requests that arrive together cannot
        // all slip under the limit.
        CountedRequest? counted;
        try
        {
            counted = ledger.TryCountRequest(binding.Id, binding.Budget, ExpectedInputTokens(binding, content));
        }
        catch (BudgetLedgerException)
        {
            return Record(call, match, Refused(BrokerErrorCodes.InternalError), model);
        }

        if (counted is null)
        {
            return Record(call, match, Refused(BrokerErrorCodes.BudgetExhausted), model);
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

        // Nothing the client sent besides the body is passed on, so there is no client header to strip. Whether the keys may be
        // used is asked again, because the client can have taken any time to send the body.
        if (!keyUse.IsAllowed()
            || (binding.KeySource is not null && !keys.TryAttach(binding.Id, binding.Auth.Name, request)))
        {
            ledger.SetInputTokens(counted, 0);
            return Finish(Refused(BrokerErrorCodes.ProfileNotUnlocked));
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            keyUse.Ended, binding.Budget.InputTokensPerDay is null ? clientGone : CancellationToken.None);
        deadline.CancelAfter(limits.UpstreamTimeout);
        try
        {
            using var response = await clients.For(binding.Id).SendAsync(request, deadline.Token);
            var status = (int)response.StatusCode;
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var answer = await BodyReader.ReadAsync(
                stream, limits.MaxResponseBytes, ArrayPool<byte>.Shared, deadline.Token);
            if (answer is null)
            {
                return Finish(Refused(BrokerErrorCodes.UpstreamResponseTooLarge), status, AuditEntry.UsageUnknown);
            }

            // Where nothing is reported, what was booked stays, unless the upstream refused the request or failed.
            var tokens = BodyInspector.ReadInputTokens(binding.Format, answer);
            if (tokens is not null || status >= 400)
            {
                ledger.SetInputTokens(counted, tokens ?? 0);
            }

            var usage = tokens is null ? AuditEntry.UsageUnknown : AuditEntry.UsageReported;

            // An upstream that repeats the key, for example in an error message, must not hand it to the client.
            if (clientGone.IsCancellationRequested || keys.IsWiped
                || (binding.KeySource is not null && (!IsPlainText(response, answer) || keys.MayBeIn(binding.Id, answer))))
            {
                CryptographicOperations.ZeroMemory(answer);
                return Finish(Refused(BrokerErrorCodes.UpstreamResponseWithheld), status, usage, tokens);
            }

            // Read only here, so that an answer that may hold the key leaves nothing in the log.
            // A provider can still fail after it sent a successful status, so every answer is looked at.
            var providerCode = BodyInspector.ReadErrorCode(answer, status);
            var outcome = new ForwardOutcome
            {
                Status = status,
                ContentType = response.Content.Headers.ContentType?.MediaType is null or MediaTypeNames.Application.Json
                    ? MediaTypeNames.Application.Json
                    : MediaTypeNames.Application.Octet,
                RetryAfter = SecondsToWait(response),
                Body = answer,
            };
            return Finish(outcome, status, usage, tokens, providerCode);
        }
        catch (OperationCanceledException)
        {
            return Finish(Refused(BrokerErrorCodes.UpstreamTimeout));
        }
        catch (HttpRequestException exception)
        {
            var isTls = exception.HttpRequestError == HttpRequestError.SecureConnectionError
                || exception.InnerException is AuthenticationException;
            if (isTls || exception.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
            {
                // There was no connection yet, so the request was not sent. After any other failure, nobody knows how far the
                // upstream came with it.
                ledger.SetInputTokens(counted, 0);
            }

            return Finish(isTls
                ? Refused(BrokerErrorCodes.UpstreamTlsFailed) with { Advice = AdviceOnCertificate(binding) }
                : Refused(BrokerErrorCodes.UpstreamUnreachable));
        }
        catch (IOException)
        {
            return Finish(Refused(BrokerErrorCodes.UpstreamUnreachable));
        }

        // Where there is no answer to pass on, the real reason counts: first the end of the keys, and then that of the client.
        ForwardOutcome Finish(
            ForwardOutcome outcome, int? status = null, string? usage = null, long? tokens = null, string? providerCode = null)
        {
            var isClientGone = outcome.ClientGone || clientGone.IsCancellationRequested;
            if (isClientGone || outcome.Error is not null)
            {
                outcome = keys.IsWiped ? new ForwardOutcome { KeysWiped = true }
                    : isClientGone ? new ForwardOutcome { ClientGone = true }
                    : outcome;
            }

            return Record(call, match, outcome, model, status, usage, tokens, providerCode);
        }
    }

    private static ForwardOutcome Refused(string error) => new() { Error = error };

    /// <summary>
    /// What to book for a request until its answer says more: one token for each byte of it. A token of a text has at least
    /// one byte, so this is rarely too low, and only by what the provider adds to the request itself.
    /// </summary>
    private static long ExpectedInputTokens(UnlockedBinding binding, byte[] content) =>
        binding.Budget.InputTokensPerDay is null ? 0 : content.Length;

    /// <summary>
    /// The broker downloads nothing to check a certificate, because that would be a connection that nobody asked for, made by
    /// the process that holds the keys. So the server has to send the intermediate certificates. A new Windows does not have
    /// every public authority either. It downloads one when another program needs it, and the broker, which reads the authorities
    /// only when it starts, finds it after the next start.
    /// </summary>
    private string AdviceOnCertificate(UnlockedBinding binding)
    {
        const string Intermediate = "The server has to send every intermediate certificate itself, because the broker downloads none";
        if (!OperatingSystem.IsWindows() || binding.CaCertificatePem is not null)
        {
            return Intermediate;
        }

        var restart = policy.Protection == ProtectionLevel.L2
            ? $"an administrator can run 'Restart-Service {BrokerAddress.WindowsServiceName}'"
            : "the user can run 'tdkd-broker unlock' again";
        return $"{Intermediate}. If Windows does not have the certificate authority yet, 'Invoke-WebRequest -UseBasicParsing "
            + $"{binding.Origin}' in PowerShell downloads it, whatever it answers. After that, {restart}";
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

    /// <summary>
    /// How long the upstream asks to wait, in whole seconds. OpenRouter limits its free models by the minute and says only in another
    /// header when that minute is over, as the milliseconds since the Unix epoch.
    /// </summary>
    private long? SecondsToWait(HttpResponseMessage response)
    {
        var pause = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - clock.GetUtcNow(),
            _ => TimeSpan.Zero,
        };
        if (pause <= TimeSpan.Zero && response.StatusCode == HttpStatusCode.TooManyRequests && ReadLimitReset(response) is { } reset)
        {
            pause = reset - clock.GetUtcNow();
        }

        return pause > TimeSpan.Zero ? (long)Math.Ceiling(pause.TotalSeconds) : null;
    }

    /// <summary>Null when the header is missing or holds no such time.</summary>
    private static DateTimeOffset? ReadLimitReset(HttpResponseMessage response) =>
        response.Headers.TryGetValues(LimitResetHeader, out var values)
        && values.ToArray() is [var text]
        && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
        && milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
            : null;

    /// <summary>
    /// A route that names its model in the path uses that one. Otherwise the body has to name exactly one model; null when it
    /// does not or cannot be read.
    /// </summary>
    private static string? RequestedModel(UpstreamRoute route, byte[] content) =>
        route.FixedModel ?? BodyInspector.ReadModel(content).Model;

    /// <summary>
    /// With an allowlist, a request without a clear model counts as one for a model that is not allowed, and so does a body with
    /// a field the broker does not know, because that field could name further models.
    /// </summary>
    private static bool ModelIsAllowed(UnlockedBinding binding, string? model, byte[] content)
    {
        if (binding.AllowedModels is null)
        {
            return true;
        }

        return BodyInspector.HasOnlyFields(content, WireFormats.RequestFields(binding.Format))
            && model is not null
            && binding.AllowsModel(model);
    }

    /// <summary>
    /// Writes the audit entry of a call and returns its outcome. Names come from the frozen table, never from the call. Of what
    /// the caller chose, only a well-formed model id gets into the log.
    /// </summary>
    private ForwardOutcome Record(
        ForwardCall call,
        RouteMatch match,
        ForwardOutcome outcome,
        string? model = null,
        int? upstreamStatus = null,
        string? usage = null,
        long? tokens = null,
        string? providerCode = null)
    {
        var entry = new AuditEntry
        {
            Time = clock.GetUtcNow(),
            Event = AuditEntry.Forward,
            Profile = match.Profile,
            Binding = match.Binding?.Name,
            Method = match.Route?.Method,
            Path = match.Route?.TemplatePath,
            Model = model is not null && ModelId.IsValid(model) ? model : null,
            UpstreamStatus = upstreamStatus,
            ProviderCode = providerCode,
            Error = outcome.KeysWiped ? KeysWipedError : outcome.ClientGone ? ClientGoneError : outcome.Error,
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
