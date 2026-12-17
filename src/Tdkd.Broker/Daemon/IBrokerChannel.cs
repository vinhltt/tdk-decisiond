namespace Tdkd.Broker.Daemon;

/// <summary>The address cannot be used for a broker. The message is shown to the user.</summary>
internal sealed class BrokerChannelException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Something listens at the address that runs under another account. The connection is closed, and nothing was sent.
/// </summary>
internal sealed class UntrustedListenerException() : Exception("Another account listens at the address of the broker");

/// <summary>
/// The address of the broker that a user unlocks, for the broker program itself: one broker asks another one for its status
/// or tells it to stop, and takes its place. Each system has one implementation; see <see cref="BrokerChannel"/>.
/// </summary>
internal interface IBrokerChannel
{
    /// <summary>
    /// True when <see cref="Listen"/> takes the address away from whatever listens there. The file of a Unix socket can be
    /// replaced by its owner. A pipe of Windows belongs to the program that created it until that program ends, so unlock
    /// has to refuse instead.
    /// </summary>
    bool CanReplaceListener { get; }

    /// <summary>
    /// Connects, and checks under which account the listener runs before the caller can send a byte. Being the right
    /// account does not make it a broker; what it answers is still only a claim.
    /// </summary>
    /// <returns>The connection, which the caller disposes, or null when nothing listens.</returns>
    /// <exception cref="UntrustedListenerException">The listener does not run as this user.</exception>
    /// <exception cref="OperationCanceledException">Something is there but takes no connection in time.</exception>
    ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Takes the address and admits only programs of this user.</summary>
    /// <exception cref="BrokerChannelException">The address cannot be taken or cannot be kept private.</exception>
    IBrokerListener Listen();
}
