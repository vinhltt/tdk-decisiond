namespace Tdkd.Client.Fallback;

/// <summary>Why a model of a list gave no answer, as printed in <c>fallback_from</c>. A published word never changes meaning.</summary>
internal static class FallbackReason
{
    public const string Unauthorized = "unauthorized";
    public const string AccountLimit = "account_limit";
    public const string Budget = "budget";
    public const string Forbidden = "forbidden";
    public const string RateLimited = "rate_limited";
    public const string Overloaded = "overloaded";
    public const string UpstreamFailed = "upstream_failed";
    public const string Timeout = "timeout";
    public const string Unreachable = "unreachable";
    public const string RequestRejected = "request_rejected";
    public const string UnusableAnswer = "unusable_answer";
    public const string SameProvider = "same_provider";
    public const string ProviderNotAvailable = "provider_not_available";
    public const string ModelNotAllowed = "model_not_allowed";
    public const string StateTooLong = "state_too_long";
    public const string Duplicate = "duplicate";
}
