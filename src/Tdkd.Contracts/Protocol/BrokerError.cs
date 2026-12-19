namespace Tdkd.Contracts.Protocol;

/// <summary>Body of an error the broker produced itself. The message never holds a key, header value or recipient.</summary>
public sealed record BrokerError
{
    public required string Code { get; init; }

    public required string Message { get; init; }
}

/// <summary>How one broker error code appears on the wire and at the client's exit.</summary>
public sealed record BrokerErrorInfo(string Code, int HttpStatus, int ExitCode);

/// <summary>Every error code the broker can return from <c>/forward</c>, <c>/status</c> and <c>/lock</c>.</summary>
public static class BrokerErrorCodes
{
    public const string InvalidRequest = "invalid_request";
    public const string RequestTooLarge = "request_too_large";
    public const string ProtocolMismatch = "protocol_mismatch";
    public const string ProfileNotFound = "profile_not_found";
    public const string ProfileNotUnlocked = "profile_not_unlocked";
    public const string BindingNotFound = "binding_not_found";
    public const string RouteNotAllowed = "route_not_allowed";
    public const string ModelNotAllowed = "model_not_allowed";
    public const string BudgetExhausted = "budget_exhausted";
    public const string UpstreamUnreachable = "upstream_unreachable";
    public const string UpstreamTlsFailed = "upstream_tls_failed";
    public const string UpstreamTimeout = "upstream_timeout";
    public const string UpstreamResponseTooLarge = "upstream_response_too_large";

    /// <summary>The upstream's answer contained the key, or could not be checked for it.</summary>
    public const string UpstreamResponseWithheld = "upstream_response_withheld";

    /// <summary>The broker is a service, which only an administrator can stop.</summary>
    public const string LockNotAllowed = "lock_not_allowed";
    public const string InternalError = "internal_error";

    public static IReadOnlyList<BrokerErrorInfo> All { get; } =
    [
        new(InvalidRequest, 400, ExitCodes.InvalidUsage),
        new(RequestTooLarge, 413, ExitCodes.InvalidUsage),
        new(ProtocolMismatch, 400, ExitCodes.ProtocolMismatch),
        new(ProfileNotFound, 404, ExitCodes.ProfileInvalid),
        new(ProfileNotUnlocked, 403, ExitCodes.ProfileNotUnlocked),
        new(BindingNotFound, 404, ExitCodes.NotAllowed),
        new(RouteNotAllowed, 403, ExitCodes.NotAllowed),
        new(ModelNotAllowed, 403, ExitCodes.NotAllowed),
        new(BudgetExhausted, 429, ExitCodes.BudgetExhausted),
        new(UpstreamUnreachable, 502, ExitCodes.UpstreamFailed),
        new(UpstreamTlsFailed, 502, ExitCodes.UpstreamFailed),
        new(UpstreamTimeout, 504, ExitCodes.UpstreamFailed),
        new(UpstreamResponseTooLarge, 502, ExitCodes.UpstreamFailed),
        new(UpstreamResponseWithheld, 502, ExitCodes.UpstreamFailed),
        new(LockNotAllowed, 403, ExitCodes.NotAllowed),
        new(InternalError, 500, ExitCodes.InternalError),
    ];

    /// <summary>Returns the row for <paramref name="code"/>, or null when this build does not know the code.</summary>
    public static BrokerErrorInfo? Find(string code) => All.FirstOrDefault(info => info.Code == code);
}
