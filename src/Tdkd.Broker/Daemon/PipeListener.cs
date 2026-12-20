using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Win32.SafeHandles;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>Serves a named pipe and admits callers by the account that Windows reports for them.</summary>
/// <remarks>
/// A pipe has one instance for every client. The first one claims the name and sets the owner and the access list for all that
/// follow, so it is created before the server starts. Afterwards only an account that may create instances can add one. A client
/// may not, or it could answer other clients on a pipe that still shows the broker as its owner. When the broker runs as the
/// user it serves, Windows cannot tell the two apart, and another program of that user can do this.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed partial class PipeListener : IBrokerListener
{
    private readonly string _pipeName;
    private readonly HashSet<SecurityIdentifier> _clients;
    private readonly byte[] _security;
    private readonly Lock _gate = new();
    private readonly List<SafePipeHandle> _instances = [];
    private NamedPipeServerStream? _first;

    private PipeListener(string pipeName, IEnumerable<SecurityIdentifier> clients)
    {
        _pipeName = pipeName;
        _clients = clients.ToHashSet();
        _security = CreateSecurity(_clients).GetSecurityDescriptorBinaryForm();
        _first = CreateInstance(isFirst: true);
    }

    /// <param name="clients">The accounts that may use the broker.</param>
    /// <exception cref="BrokerChannelException">Another program has the name.</exception>
    public static PipeListener Claim(string pipeName, IEnumerable<SecurityIdentifier> clients)
    {
        try
        {
            return new PipeListener(pipeName, clients);
        }
        catch (Win32Exception exception)
        {
            throw new BrokerChannelException(
                exception.NativeErrorCode == BrokerPipe.AccessDenied
                    ? $"Another program already serves the pipe {pipeName}. Windows gives the name back only when that program ends"
                    : $"The pipe {pipeName} cannot be created: {exception.Message}",
                exception);
        }
    }

    public void AddTo(IWebHostBuilder server, Action<ListenOptions> configure) => server
        .UseNamedPipes(options => options.CreateNamedPipeServerStream =
            _ => Interlocked.Exchange(ref _first, null) ?? CreateInstance(isFirst: false))
        .ConfigureKestrel(options => options.ListenNamedPipe(_pipeName, configure));

    /// <summary>Nothing to do: the server has taken the first instance.</summary>
    public void HandOver()
    {
    }

    public BrokerPeer? Admit(ConnectionContext connection)
    {
        if (connection.Features.Get<IConnectionNamedPipeFeature>()?.NamedPipe is not { } pipe
            || AccountOf(pipe) is not { } account
            || !_clients.Contains(account)
            || GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var processId) == 0)
        {
            return null;
        }

        // Windows does not tell in which folder another program works.
        return new BrokerPeer((int)processId, account.Value, WorkingDirectory: null);
    }

    /// <summary>
    /// Nothing to do: a pipe cannot be given up while a client is connected. Whoever wants the name waits until the last
    /// instance is closed.
    /// </summary>
    public void Release()
    {
    }

    /// <summary>
    /// Closes what the server left open. It can lose an instance whose client comes and goes while it stops, and the name
    /// would stay taken until this process ends.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _instances.ForEach(instance => instance.Dispose());
            _instances.Clear();
        }
    }

    /// <summary>
    /// Asks Windows under which account the client opened the pipe. The client allows no more than that, so this process
    /// cannot act in its name.
    /// </summary>
    private static SecurityIdentifier? AccountOf(NamedPipeServerStream pipe)
    {
        SecurityIdentifier? account = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                account = identity.User;
            });
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or UnauthorizedAccessException or SecurityException)
        {
            // The client is gone, or it hides who it is.
            return null;
        }

        return account;
    }

    private static PipeSecurity CreateSecurity(IEnumerable<SecurityIdentifier> clients)
    {
        var security = new PipeSecurity();
        var server = BrokerPipe.OwnAccount;

        // Clients recognize the broker by the owner. Without this, the pipe of an administrator would belong to the group of
        // all administrators.
        security.SetOwner(server);
        foreach (var client in clients)
        {
            security.AddAccessRule(new PipeAccessRule(client, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(server, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    /// <summary>
    /// Creates the instance directly, because .NET has no option to refuse clients on other computers. An entry against the
    /// group of network logons would refuse them as well, but also everybody who uses this computer through SSH.
    /// </summary>
    /// <exception cref="Win32Exception">The instance cannot be created.</exception>
    private unsafe NamedPipeServerStream CreateInstance(bool isFirst)
    {
        const uint bothWays = 0x3; // PIPE_ACCESS_DUPLEX
        const uint overlapped = 0x40000000;
        const uint claimName = 0x80000; // FILE_FLAG_FIRST_PIPE_INSTANCE
        const uint bytesFromThisComputer = 0x8; // PIPE_TYPE_BYTE, PIPE_REJECT_REMOTE_CLIENTS
        const uint unlimited = 255;
        const uint bufferSize = 4096;
        SafePipeHandle handle;
        fixed (byte* security = _security)
        {
            var attributes = new SecurityAttributes { Size = (uint)sizeof(SecurityAttributes), Descriptor = security };
            handle = CreateNamedPipeW(
                BrokerPipe.PathOf(_pipeName), bothWays | overlapped | (isFirst ? claimName : 0), bytesFromThisComputer,
                unlimited, bufferSize, bufferSize, 0, &attributes);
        }

        if (handle.IsInvalid)
        {
            var failure = new Win32Exception(Marshal.GetLastPInvokeError());
            handle.Dispose();
            throw failure;
        }

        lock (_gate)
        {
            _instances.RemoveAll(instance => instance.IsClosed);
            _instances.Add(handle);
        }

        return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct SecurityAttributes
    {
        public uint Size;
        public byte* Descriptor;
        public int InheritHandle;
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial SafePipeHandle CreateNamedPipeW(
        string name, uint openMode, uint pipeMode, uint instances, uint outputSize, uint inputSize, uint timeout,
        SecurityAttributes* security);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}
