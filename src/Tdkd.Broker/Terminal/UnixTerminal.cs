using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Terminal;

/// <summary>The controlling terminal on Linux and macOS, opened as <c>/dev/tty</c>.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class UnixTerminal : IUserTerminal
{
    private const string ControllingTerminal = "/dev/tty";

    // The kernel keeps only the start of a longer line, at most 4096 bytes on Linux and 1024 on macOS, and says nothing. A
    // line that reaches the limit may therefore be cut off, so it is refused instead of storing half a key.
    private static readonly int MaxSecretBytes = OperatingSystem.IsMacOS() ? 1000 : 4000;
    private static readonly int BufferSize = MaxSecretBytes + 256;

    private readonly SafeFileHandle _device;

    private UnixTerminal(SafeFileHandle device) => _device = device;

    public static UnixTerminal Open()
    {
        var device = LibC.OpenTerminal(ControllingTerminal);
        if (device.IsInvalid)
        {
            device.Dispose();
            throw new NoTerminalException();
        }

        return new UnixTerminal(device);
    }

    public byte[] ReadSecret(string prompt)
    {
        // Echo is off before the prompt appears, so nothing typed after the prompt can show up.
        using (new EchoOff(_device))
        {
            Write(Encoding.UTF8.GetBytes(prompt));
            return ReadLineBytes();
        }
    }

    public string ReadLine(string prompt)
    {
        Write(Encoding.UTF8.GetBytes(prompt));
        return Encoding.UTF8.GetString(ReadLineBytes());
    }

    public void WriteLine(string text) => Write(Encoding.UTF8.GetBytes(text + "\n"));

    public void WriteSecretLine(ReadOnlySpan<byte> secret)
    {
        Write(secret);
        Write("\n"u8);
    }

    public void Dispose() => _device.Dispose();

    private byte[] ReadLineBytes()
    {
        // Pinned, so that the garbage collector cannot leave a copy behind when it compacts the heap.
        var buffer = GC.AllocateArray<byte>(BufferSize, pinned: true);
        try
        {
            var length = 0;
            while (length < buffer.Length)
            {
                var count = LibC.Read(_device, buffer.AsSpan(length));
                if (count == 0 && length == 0)
                {
                    throw new OperationCanceledException("The input ended before a line was typed");
                }

                var line = buffer.AsSpan(0, length + count);
                var end = line[length..].IndexOf((byte)'\n');
                if (end >= 0 || count == 0)
                {
                    return CopyWithoutLineEnd(end >= 0 ? line[..(length + end)] : line);
                }

                length += count;
            }

            throw new SecretTooLongException(MaxSecretBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static byte[] CopyWithoutLineEnd(ReadOnlySpan<byte> line)
    {
        line = line.TrimEnd((byte)'\r');
        if (line.Length > MaxSecretBytes)
        {
            throw new SecretTooLongException(MaxSecretBytes);
        }

        var copy = GC.AllocateArray<byte>(line.Length, pinned: true);
        line.CopyTo(copy);
        return copy;
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            bytes = bytes[LibC.Write(_device, bytes)..];
        }
    }

    /// <summary>
    /// Turns echo off and back on. It also restores echo when a signal ends the process in between, because otherwise the
    /// user's shell would stay silent.
    /// </summary>
    private sealed class EchoOff : IDisposable
    {
        private static readonly PosixSignal[] EndingSignals =
            [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT];

        private readonly SafeFileHandle _device;
        private readonly byte[] _original;
        private readonly List<PosixSignalRegistration> _registrations = [];

        public EchoOff(SafeFileHandle device)
        {
            _device = device;
            _original = LibC.GetAttributes(device);
            foreach (var signal in EndingSignals)
            {
                // The handler leaves the default action in place, so the process still ends.
                _registrations.Add(PosixSignalRegistration.Create(signal, _ => Restore()));
            }

            // Suspending here would hand a terminal without echo to the shell.
            _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGTSTP, context => context.Cancel = true));

            LibC.SetAttributes(device, LibC.WithoutEcho(_original));
        }

        public void Dispose()
        {
            Restore();
            _registrations.ForEach(registration => registration.Dispose());
        }

        /// <summary>Also drops unread input, so the rest of a pasted text never reaches the shell.</summary>
        private void Restore() => LibC.SetAttributes(_device, _original);
    }
}
