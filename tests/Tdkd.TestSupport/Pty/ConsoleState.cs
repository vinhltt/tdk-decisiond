using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Tdkd.Broker.Terminal;

namespace Tdkd.TestSupport.Pty;

/// <summary>
/// What the console of this process holds at the moment. What waits there may be a passphrase or a key, so this counts the
/// events, leaves them where they are, and looks at no character.
/// </summary>
/// <param name="WaitingKeys">Events of a key that goes down or up.</param>
/// <param name="OtherEvents">Events of the window or the mouse.</param>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial record ConsoleState(uint KeyboardMode, int WaitingKeys, int OtherEvents, bool IsCursorAtLineStart)
{
    private const int EventSize = 20; // INPUT_RECORD
    private const int MaxEvents = 1024;

    /// <summary>A console that hangs would keep this process as well.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The work of the helper program: writes the state to standard output, as JSON.</summary>
    /// <returns>The exit code of the helper program.</returns>
    public static int Print()
    {
        var reading = Task.Run(Read);
        if (!reading.Wait(Timeout))
        {
            return 1;
        }

        Console.WriteLine(JsonSerializer.Serialize(reading.Result));
        return 0;
    }

    private static ConsoleState Read()
    {
        using var keyboard = WindowsConsole.Open(WindowsConsole.Input);
        using var screen = WindowsConsole.Open(WindowsConsole.Output);
        var (keys, others) = CountEvents(keyboard);
        return new ConsoleState(WindowsConsole.GetMode(keyboard), keys, others, WindowsConsole.IsAtLineStart(screen));
    }

    private static (int Keys, int Others) CountEvents(SafeFileHandle keyboard)
    {
        var events = new byte[EventSize * MaxEvents];
        try
        {
            fixed (byte* buffer = events)
            {
                if (PeekConsoleInputW(keyboard, buffer, MaxEvents, out var count) == 0)
                {
                    throw new IOException($"The console does not show its waiting input: error {Marshal.GetLastPInvokeError()}");
                }

                // The first two bytes of an event say what it is.
                const ushort key = 1; // KEY_EVENT
                var keys = Enumerable.Range(0, (int)count).Count(index => BitConverter.ToUInt16(events, index * EventSize) == key);
                return (keys, (int)count - keys);
            }
        }
        finally
        {
            Array.Clear(events);
        }
    }

    /// <summary>Copies events without taking them out of the queue.</summary>
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int PeekConsoleInputW(SafeFileHandle keyboard, byte* events, uint length, out uint count);
}
