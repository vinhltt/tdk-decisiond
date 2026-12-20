using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Terminal;

/// <summary>The calls of the Windows console that .NET does not offer. Text is UTF-16, whatever code page the console has.</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsConsole
{
    /// <summary>The keyboard and the screen of the console, also when the standard streams lead elsewhere.</summary>
    public const string Input = "CONIN$";
    public const string Output = "CONOUT$";

    public const uint ProcessedInput = 0x1; // Ctrl-C stops the program instead of being typed
    public const uint LineInput = 0x2;
    public const uint EchoInput = 0x4;
    public const uint WindowInput = 0x8;
    public const uint MouseInput = 0x10;
    public const uint VirtualTerminalInput = 0x200;

    private const uint ReadAndWrite = 0xC0000000; // GENERIC_READ, GENERIC_WRITE
    private const uint ShareReadAndWrite = 3;
    private const uint OpenExisting = 3;

    /// <summary>
    /// False when the process has no console, and also when its console was made without a window. The input of such a
    /// console opens, but nobody can type there. A terminal program and a remote shell give a console with a window that is
    /// not shown.
    /// </summary>
    public static bool HasWindow => GetConsoleWindow() != 0;

    /// <summary>Returns an invalid handle when the process has no console.</summary>
    public static SafeFileHandle Open(string name) =>
        CreateFileW(name, ReadAndWrite, ShareReadAndWrite, 0, OpenExisting, 0, 0);

    public static bool IsConsole(SafeFileHandle handle) => GetConsoleMode(handle, out _) != 0;

    public static uint GetMode(SafeFileHandle console)
    {
        Require(GetConsoleMode(console, out var mode));
        return mode;
    }

    public static void SetMode(SafeFileHandle console, uint mode) => Require(SetConsoleMode(console, mode));

    /// <summary>Forgets what was typed and not read.</summary>
    public static void DiscardInput(SafeFileHandle input) => Require(FlushConsoleInputBuffer(input));

    /// <summary>
    /// Waits for a line and returns the number of characters in <paramref name="buffer"/>, the line end included. Ctrl-C
    /// returns zero. A longer line fills the buffer and has no line end in it.
    /// </summary>
    /// <param name="endingCharacters">Control characters that end the input at once, as a bit mask; they are part of the result.</param>
    public static int ReadLine(SafeFileHandle input, Span<char> buffer, uint endingCharacters)
    {
        var control = new ReadControl { Length = (uint)Marshal.SizeOf<ReadControl>(), EndingCharacters = endingCharacters };
        using var alarm = new ReaderAlarm(input);
        Require(ReadConsoleW(input, ref MemoryMarshal.GetReference(buffer), (uint)buffer.Length, out var count, ref control));
        return (int)count;
    }

    /// <summary>
    /// Makes the console look again at what was typed. It adds an event that is no key, so it changes nothing in a line.
    /// </summary>
    public static void WakeReader(SafeFileHandle input)
    {
        // The console sends such events itself, and every reader of lines passes over them. A failure is left to the read, which
        // reports it.
        const ushort focus = 0x10; // FOCUS_EVENT
        var nudge = new FocusEvent { Kind = focus, HasFocus = 1 };
        _ = WriteConsoleInputW(input, ref nudge, 1, out _);
    }

    public static void Write(SafeFileHandle output, ReadOnlySpan<char> text)
    {
        while (text.Length > 0)
        {
            // The system refuses very long texts as a whole.
            var part = text[..Math.Min(text.Length, 8192)];
            Require(WriteConsoleW(output, ref MemoryMarshal.GetReference(part), (uint)part.Length, out var written, 0));
            text = text[(int)written..];
        }
    }

    public static bool IsAtLineStart(SafeFileHandle output)
    {
        Require(GetConsoleScreenBufferInfo(output, out var screen));
        return screen.CursorColumn == 0;
    }

    private static void Require(int result)
    {
        if (result == 0)
        {
            var failure = new Win32Exception(Marshal.GetLastPInvokeError());
            throw new IOException($"The terminal failed: {failure.Message}", failure);
        }
    }

    /// <summary>
    /// Wakes a read that sleeps although keys are waiting. The console first looks for keys and then puts the reader to sleep, and
    /// a key that arrives in between wakes nobody. A pasted secret, or the Enter behind it, would stay unread until the user
    /// presses another key.
    /// </summary>
    /// <remarks>
    /// Microsoft corrected this in https://github.com/microsoft/terminal/pull/18816. The console that comes with Windows Server 2025
    /// still does it.
    /// </remarks>
    private sealed class ReaderAlarm : IDisposable
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

        private readonly SafeFileHandle _input;
        private readonly Timer _timer;

        public ReaderAlarm(SafeFileHandle input)
        {
            _input = input;
            _timer = new Timer(_ => WakeIfKeysWait(), null, Interval, Interval);
        }

        public void Dispose()
        {
            // Afterwards the handle may be closed.
            using var ended = new ManualResetEvent(false);
            if (_timer.Dispose(ended))
            {
                ended.WaitOne();
            }
        }

        private void WakeIfKeysWait()
        {
            // A reader that is awake takes everything at once.
            if (GetNumberOfConsoleInputEvents(_input, out var waiting) != 0 && waiting > 0)
            {
                WakeReader(_input);
            }
        }
    }

    /// <summary>An INPUT_RECORD about the focus of the window.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 20)]
    private struct FocusEvent
    {
        public ushort Kind;
        public int HasFocus;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReadControl
    {
        public uint Length;
        public uint InitialCharacters;
        public uint EndingCharacters;
        public uint KeyState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenBuffer
    {
        public short Columns;
        public short Rows;
        public short CursorColumn;
        public short CursorRow;
        public ushort Attributes;
        public short Left;
        public short Top;
        public short Right;
        public short Bottom;
        public short LargestColumns;
        public short LargestRows;
    }

    [LibraryImport("kernel32")]
    private static partial nint GetConsoleWindow();

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetConsoleMode(SafeFileHandle console, out uint mode);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int SetConsoleMode(SafeFileHandle console, uint mode);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int FlushConsoleInputBuffer(SafeFileHandle input);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetNumberOfConsoleInputEvents(SafeFileHandle input, out uint count);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int WriteConsoleInputW(SafeFileHandle input, ref FocusEvent record, uint length, out uint written);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ReadConsoleW(
        SafeFileHandle input, ref char buffer, uint length, out uint count, ref ReadControl control);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WriteConsoleW(
        SafeFileHandle output, ref char text, uint length, out uint written, nint reserved);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetConsoleScreenBufferInfo(SafeFileHandle output, out ScreenBuffer screen);
}
