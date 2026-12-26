namespace Tdkd.Client.Transport;

/// <summary>The HTTP statuses of a provider that mean more than their class.</summary>
internal static class UpstreamStatus
{
    public const int Unauthorized = 401;
    public const int PaymentRequired = 402;
    public const int Forbidden = 403;
    public const int RequestTimeout = 408;
    public const int Conflict = 409;
    public const int TooManyRequests = 429;
    public const int Overloaded = 529; // Used by TypeSafe.
}
