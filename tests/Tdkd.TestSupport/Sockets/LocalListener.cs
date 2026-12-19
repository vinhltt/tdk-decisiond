using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Tdkd.TestSupport.Sockets;

/// <summary>Accepts connections at the address of a broker, as any program of the user could.</summary>
internal abstract class LocalListener : IDisposable
{
    public static LocalListener Start(string address) =>
        OperatingSystem.IsWindows() ? new PipeListener(address) : new SocketListener(address);

    public abstract Task<Stream> AcceptAsync(CancellationToken cancellationToken);

    /// <summary>Returns a connection that was made before this call and not accepted yet.</summary>
    public abstract Stream? TryAccept();

    public abstract void Dispose();

    private sealed class SocketListener : LocalListener
    {
        private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        public SocketListener(string path)
        {
            File.Delete(path);
            _socket.Bind(new UnixDomainSocketEndPoint(path));
            _socket.Listen();
        }

        public override async Task<Stream> AcceptAsync(CancellationToken cancellationToken) =>
            new NetworkStream(await _socket.AcceptAsync(cancellationToken), ownsSocket: true);

        public override Stream? TryAccept() =>
            _socket.Poll(0, SelectMode.SelectRead) ? new NetworkStream(_socket.Accept(), ownsSocket: true) : null;

        public override void Dispose() => _socket.Dispose();
    }

    /// <summary>Always keeps one instance of the pipe that waits for the next client.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class PipeListener : LocalListener
    {
        private const int BufferSize = 4096;

        private readonly string _name;
        private NamedPipeServerStream _next;

        public PipeListener(string name)
        {
            _name = name;
            _next = CreateInstance();
        }

        public override async Task<Stream> AcceptAsync(CancellationToken cancellationToken)
        {
            var accepted = _next;
            await accepted.WaitForConnectionAsync(cancellationToken);
            _next = CreateInstance();
            return accepted;
        }

        /// <summary>A client of a pipe is accepted the moment it connects, so there is never one left.</summary>
        public override Stream? TryAccept() => null;

        public override void Dispose() => _next.Dispose();

        private NamedPipeServerStream CreateInstance()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var security = new PipeSecurity();

            // Without this, the pipe of an administrator belongs to the group of all administrators.
            security.SetOwner(identity.User!);
            security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
            return NamedPipeServerStreamAcl.Create(
                _name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, BufferSize, BufferSize, security);
        }
    }
}
