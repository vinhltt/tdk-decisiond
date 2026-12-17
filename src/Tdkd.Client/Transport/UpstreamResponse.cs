namespace Tdkd.Client.Transport;

/// <summary>What the provider or endpoint answered, whatever the status.</summary>
/// <param name="RetryAfter">How long the upstream asks to wait; null when it does not say.</param>
internal sealed record UpstreamResponse(int Status, byte[] Body, TimeSpan? RetryAfter = null);
