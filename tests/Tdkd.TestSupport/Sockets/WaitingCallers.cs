using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Tdkd.TestSupport.Sockets;

/// <summary>Programs that wait at a Unix socket whose owner accepts nobody, as many as the system lets wait there.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class WaitingCallers : IDisposable
{
    private const int MoreThanAnyQueue = 10_000;

    private readonly List<Socket> _callers = [];

    private WaitingCallers()
    {
    }

    /// <summary>Returns once the system turns the next caller away.</summary>
    public static async Task<WaitingCallers> FillQueueAsync(string socketPath, CancellationToken cancellationToken)
    {
        var waiting = new WaitingCallers();
        try
        {
            while (await waiting.TryAddAsync(socketPath, cancellationToken))
            {
                if (waiting._callers.Count > MoreThanAnyQueue)
                {
                    throw new InvalidOperationException("The queue does not fill up, so its owner accepts callers");
                }
            }

            return waiting;
        }
        catch
        {
            waiting.Dispose();
            throw;
        }
    }

    public void Dispose() => _callers.ForEach(caller => caller.Dispose());

    private async Task<bool> TryAddAsync(string socketPath, CancellationToken cancellationToken)
    {
        var caller = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { Blocking = false };
        _callers.Add(caller);
        try
        {
            await caller.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
            return true;
        }
        catch (SocketException exception) when (exception.SocketErrorCode == Refusal)
        {
            return false;
        }
    }

    private static SocketError Refusal => OperatingSystem.IsMacOS() ? SocketError.ConnectionRefused : SocketError.WouldBlock;
}
