namespace Tdkd.Broker.Daemon;

/// <summary>Bounds on one forwarded request, so that neither side can fill the broker's memory or hold it forever.</summary>
/// <param name="MaxRequestBytes">Largest request body; the largest limit any built-in provider documents is 32 MiB.</param>
/// <param name="MaxResponseBytes">Largest upstream response body. A decision response is a few kilobytes.</param>
/// <param name="UpstreamTimeout">Time for the whole upstream exchange, from connecting to the last body byte.</param>
internal sealed record ForwardLimits(long MaxRequestBytes, long MaxResponseBytes, TimeSpan UpstreamTimeout)
{
    public static ForwardLimits Default { get; } = new(32 * 1024 * 1024, 8 * 1024 * 1024, TimeSpan.FromSeconds(60));
}
