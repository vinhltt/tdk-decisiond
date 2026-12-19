namespace Tdkd.Client.Providers;

/// <summary>What the body of a failed response adds to its HTTP status.</summary>
internal enum UpstreamErrorKind
{
    /// <summary>Nothing: the status says all there is to know.</summary>
    Other,

    /// <summary>The model, or a content filter in front of it, declined the request.</summary>
    Refusal,

    /// <summary>The account has no credit left or used up a quota, so asking again does not help.</summary>
    AccountLimit,
}

/// <param name="Code">The provider's own error code, which its documentation explains; null when the body has none.</param>
internal sealed record UpstreamError(UpstreamErrorKind Kind, string? Code)
{
    public static UpstreamError Unknown { get; } = new(UpstreamErrorKind.Other, null);

    /// <summary>Ends a sentence with the code, or is empty.</summary>
    public string Note => Code is null ? "" : $" ({Code})";
}
