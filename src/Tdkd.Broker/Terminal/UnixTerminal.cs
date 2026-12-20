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

    private const int MaxLineBytes = 4000;

    // The terminal of Linux keeps only the first 4096 bytes of a line that it shows, and says nothing. With room to spare,
    // such a line is still too long, and it is refused.
    private const int LineBufferSize = MaxLineBytes + 256;

    private const int InputBufferSize = 512;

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
        using var editing = new OwnLineEditing(_device);
        using var line = new SecretLine(editing.Keys, MaxLineBytes);
        Write(Encoding.UTF8.GetBytes(prompt));

        // Pinned, so that the garbage collector cannot leave a copy behind when it compacts the heap.
        var input = GC.AllocateArray<byte>(InputBufferSize, pinned: true);
        try
        {
            while (true)
            {
                // Nothing comes only from a terminal that is gone.
                var count = LibC.Read(_device, input);
                if (count == 0)
                {
                    throw InputEnded();
                }

                // What follows the line end, as in a pasted text of several lines, is dropped with the buffer.
                foreach (var typed in input.AsSpan(0, count))
                {
                    switch (line.Type(typed))
                    {
                        case LineProgress.Cancelled:
                            throw InputEnded();

                        case LineProgress.Finished:
                            Write("\n"u8);
                            return line.ToSecret();
                    }
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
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
        var buffer = GC.AllocateArray<byte>(LineBufferSize, pinned: true);
        try
        {
            var length = 0;
            while (length < buffer.Length)
            {
                var count = LibC.Read(_device, buffer.AsSpan(length));
                if (count == 0 && length == 0)
                {
                    throw InputEnded();
                }

                var line = buffer.AsSpan(0, length + count);
                var end = line[length..].IndexOf((byte)'\n');
                if (end >= 0 || count == 0)
                {
                    return CopyWithoutLineEnd(end >= 0 ? line[..(length + end)] : line);
                }

                length += count;
            }

            throw new SecretTooLongException(MaxLineBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static byte[] CopyWithoutLineEnd(ReadOnlySpan<byte> line)
    {
        line = line.TrimEnd((byte)'\r');
        if (line.Length > MaxLineBytes)
        {
            throw new SecretTooLongException(MaxLineBytes);
        }

        var copy = GC.AllocateArray<byte>(line.Length, pinned: true);
        line.CopyTo(copy);
        return copy;
    }

    private static OperationCanceledException InputEnded() => new("The input ended before a line was typed");

    private void Write(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            bytes = bytes[LibC.Write(_device, bytes)..];
        }
    }

    /// <summary>
    /// Takes the line editing over from the terminal and gives it back. It also gives it back when a signal ends the process
    /// in between, because otherwise the user's shell would stay silent.
    /// </summary>
    private sealed class OwnLineEditing : IDisposable
    {
        private static readonly PosixSignal[] EndingSignals =
            [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT];

        private readonly SafeFileHandle _device;
        private readonly TerminalSettings _original;
        private readonly List<PosixSignalRegistration> _registrations = [];

        public OwnLineEditing(SafeFileHandle device)
        {
            _device = device;
            _original = new TerminalSettings(LibC.GetAttributes(device));
            foreach (var signal in EndingSignals)
            {
                // The handler leaves the default action in place, so the process still ends.
                _registrations.Add(PosixSignalRegistration.Create(signal, _ => Restore()));
            }

            // Suspending here would hand a terminal without echo to the shell. The key for it is off, but another program can
            // still send the signal.
            _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGTSTP, context => context.Cancel = true));

            LibC.SetAttributes(device, _original.ForOwnLineEditing().Attributes);
        }

        public LineKeys Keys => _original.Keys;

        public void Dispose()
        {
            Restore();
            _registrations.ForEach(registration => registration.Dispose());
        }

        /// <summary>Also drops unread input, so the rest of a pasted text never reaches the shell.</summary>
        private void Restore() => LibC.SetAttributes(_device, _original.Attributes);
    }
}
