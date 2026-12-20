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
    /// Why no program can ever listen at this address, or null when one can. Unlock asks this before the user types a
    /// passphrase for nothing.
    /// </summary>
    string? Problem => null;

    /// <summary>
    /// True when a broker may be there although <see cref="ConnectAsync"/> returned null, because the system gives the same
    /// answer for one that hangs. Whoever tells the user that no broker answers then has to say so.
    /// </summary>
    bool MayHideBroker => false;

    /// <summary>
    /// Connects, and checks under which account the listener runs before the caller can send a byte. Being the right
    /// account does not make it a broker; what it answers is still only a claim.
    /// </summary>
    /// <returns>The connection, which the caller disposes, or null when nothing listens.</returns>
    /// <exception cref="UntrustedListenerException">The listener does not run as this user.</exception>
    /// <exception cref="OperationCanceledException">Something is there but takes no connection in time.</exception>
    /// <exception cref="BrokerChannelException">The system does not let this program find out whether something listens.</exception>
    ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Keeps the other unlock commands of this user from taking the address until the result is disposed, or this program ends
    /// in any other way. Without it, two of them could both find the address free, and the one that loses it would be left
    /// with keys that nobody can lock.
    /// </summary>
    /// <remarks>
    /// Null means that there is nothing to reserve: the system gives the address to one program only, as it does with a pipe of
    /// Windows, so <see cref="Listen"/> fails for the second one.
    /// </remarks>
    /// <exception cref="OperationCanceledException">Another program keeps the reservation.</exception>
    /// <exception cref="BrokerChannelException">The address cannot be reserved.</exception>
    ValueTask<IDisposable?> ReserveAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IDisposable?>(null);

    /// <summary>Takes the address and admits only programs of this user.</summary>
    /// <exception cref="BrokerChannelException">The address cannot be taken or cannot be kept private.</exception>
    IBrokerListener Listen();
}
