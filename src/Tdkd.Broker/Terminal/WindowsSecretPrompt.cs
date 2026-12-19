using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Terminal;

/// <summary>The Windows console, opened as <c>CONIN$</c> and <c>CONOUT$</c>.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsSecretPrompt : IUserTerminal
{
    // The limit of the Linux terminal, so that a secret that one system accepts is accepted by the other as well.
    private const int MaxSecretBytes = 4000;

    // Some versions of Windows drop what does not fit into this buffer. With room to spare, such a line is still too long.
    private const int BufferLength = MaxSecretBytes + 256;

    private const char EndOfTransmission = '\u0004'; // Ctrl-D, the habit of other systems
    private const char EndOfFile = '\u001a'; // Ctrl-Z, the habit of Windows
    private const uint EndingCharacters = (1u << EndOfTransmission) | (1u << EndOfFile);

    private readonly SafeFileHandle _screen;

    private WindowsSecretPrompt(SafeFileHandle screen) => _screen = screen;

    public static WindowsSecretPrompt Open()
    {
        if (!WindowsConsole.HasWindow)
        {
            throw new NoTerminalException();
        }

        using var keyboard = WindowsConsole.Open(WindowsConsole.Input);
        var screen = WindowsConsole.Open(WindowsConsole.Output);
        if (keyboard.IsInvalid || screen.IsInvalid)
        {
            screen.Dispose();
            throw new NoTerminalException();
        }

        return new WindowsSecretPrompt(screen);
    }

    public byte[] ReadSecret(string prompt)
    {
        var secret = ReadLineBytes(prompt, isShown: false);

        // Not every version of Windows moves to the next line when Enter is not echoed.
        if (!WindowsConsole.IsAtLineStart(_screen))
        {
            WindowsConsole.Write(_screen, "\r\n");
        }

        return secret;
    }

    public string ReadLine(string prompt) => Encoding.UTF8.GetString(ReadLineBytes(prompt, isShown: true));

    public void WriteLine(string text) => WindowsConsole.Write(_screen, text.ReplaceLineEndings("\r\n") + "\r\n");

    public void WriteSecretLine(ReadOnlySpan<byte> secret)
    {
        var text = GC.AllocateArray<char>(Encoding.UTF8.GetCharCount(secret), pinned: true);
        try
        {
            Encoding.UTF8.GetChars(secret, text);
            WindowsConsole.Write(_screen, text);
            WindowsConsole.Write(_screen, "\r\n");
        }
        finally
        {
            Clear(text);
        }
    }

    public void Dispose() => _screen.Dispose();

    private byte[] ReadLineBytes(string prompt, bool isShown)
    {
        // Opened for every line: what one read left over belongs to its handle and must not become the next answer.
        using var keyboard = WindowsConsole.Open(WindowsConsole.Input);
        if (keyboard.IsInvalid)
        {
            throw new NoTerminalException();
        }

        // Pinned, so that the garbage collector cannot leave a copy behind when it compacts the heap.
        var buffer = GC.AllocateArray<char>(BufferLength, pinned: true);
        try
        {
            // Echo is off before the prompt appears, so nothing typed after the prompt can show up.
            using (new InputMode(keyboard, isShown))
            {
                WindowsConsole.Write(_screen, prompt);
                var count = WindowsConsole.ReadLine(keyboard, buffer, EndingCharacters);
                return ToBytes(buffer.AsSpan(0, count));
            }
        }
        finally
        {
            Clear(buffer);
        }
    }

    private static byte[] ToBytes(ReadOnlySpan<char> typed)
    {
        if (typed.IsEmpty || typed.IndexOfAny(EndOfTransmission, EndOfFile) >= 0)
        {
            throw new OperationCanceledException("The input ended before a line was typed");
        }

        var end = typed.IndexOf('\r');
        var length = end < 0 ? int.MaxValue : Encoding.UTF8.GetByteCount(typed[..end]);
        if (length > MaxSecretBytes)
        {
            throw new SecretTooLongException(MaxSecretBytes);
        }

        var bytes = GC.AllocateArray<byte>(length, pinned: true);
        Encoding.UTF8.GetBytes(typed[..end], bytes);
        return bytes;
    }

    private static void Clear(char[] text) => CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(text.AsSpan()));

    /// <summary>
    /// Sets how the console treats what is typed, and puts the old mode back. The mode belongs to the console and outlives
    /// this process, so it is also restored when Ctrl-C or the end of the session stops the process in between.
    /// </summary>
    private sealed class InputMode : IDisposable
    {
        private static readonly PosixSignal[] EndingSignals =
            [PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGHUP, PosixSignal.SIGTERM];

        private readonly SafeFileHandle _keyboard;
        private readonly bool _isShown;
        private readonly uint _original;
        private readonly List<PosixSignalRegistration> _registrations = [];

        public InputMode(SafeFileHandle keyboard, bool isShown)
        {
            _keyboard = keyboard;
            _isShown = isShown;
            _original = WindowsConsole.GetMode(keyboard);
            foreach (var signal in EndingSignals)
            {
                // The handler leaves the default action in place, so the process still ends.
                _registrations.Add(PosixSignalRegistration.Create(signal, _ => Restore()));
            }

            const uint disturbing = WindowsConsole.EchoInput | WindowsConsole.WindowInput | WindowsConsole.MouseInput
                | WindowsConsole.VirtualTerminalInput;
            WindowsConsole.SetMode(
                keyboard,
                (_original & ~disturbing) | WindowsConsole.ProcessedInput | WindowsConsole.LineInput
                | (isShown ? WindowsConsole.EchoInput : 0));
        }

        public void Dispose()
        {
            Restore();
            _registrations.ForEach(registration => registration.Dispose());
        }

        private void Restore()
        {
            if (!_isShown)
            {
                // The rest of a pasted text must never reach the shell.
                WindowsConsole.DiscardInput(_keyboard);
            }

            WindowsConsole.SetMode(_keyboard, _original);
        }
    }
}
