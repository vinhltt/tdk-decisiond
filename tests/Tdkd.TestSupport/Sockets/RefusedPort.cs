using System.Net;
using System.Net.Sockets;

namespace Tdkd.TestSupport.Sockets;

/// <summary>
/// A port of 127.0.0.1 that refuses every connection. The system gives it to no other program while this exists.
/// </summary>
/// <remarks>
/// The port is the client's end of a connection. A socket that is only bound to a port would keep it as well, but macOS leaves
/// a connection to such a port without an answer instead of refusing it.
/// </remarks>
public sealed class RefusedPort : IDisposable
{
    private readonly TcpListener _peer = new(IPAddress.Loopback, 0);
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

    public RefusedPort()
    {
        _peer.Start();
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _socket.Connect(_peer.LocalEndpoint);
    }

    public int Number => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    /// <summary>The address of a server that does not run.</summary>
    public string Origin => $"http://127.0.0.1:{Number}";

    public void Dispose()
    {
        _socket.Dispose();
        _peer.Dispose();
    }
}
