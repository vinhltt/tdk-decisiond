using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Transport;

/// <summary>Opens connections to a broker and checks who listens at the other end.</summary>
internal interface IBrokerTransport
{
    /// <summary>
    /// Connects to <paramref name="address"/>. Nothing is sent before the listener is known to be the broker's account, so a
    /// returned stream is safe for the content of a request.
    /// </summary>
    /// <exception cref="ClientException">Another account listens there.</exception>
    Task<ConnectResult> ConnectAsync(BrokerAddress address, CancellationToken cancellationToken);
}

/// <param name="Stream">The connection, or null when there is none.</param>
/// <param name="Problem">Why there is no connection; null when simply nothing listens.</param>
internal readonly record struct ConnectResult(Stream? Stream, string? Problem)
{
    public static ConnectResult NothingListens { get; } = new(null, null);
}
