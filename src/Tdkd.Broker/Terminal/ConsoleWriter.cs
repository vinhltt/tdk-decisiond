using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Terminal;

/// <summary>
/// Writes to a Windows console in UTF-16. The writer of .NET uses the code page of the console instead, which on most
/// machines lacks characters that the broker prints, such as the one that stands for the hidden part of a key.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ConsoleWriter : TextWriter
{
    private readonly SafeFileHandle _screen;

    private ConsoleWriter(SafeFileHandle screen) => _screen = screen;

    public override Encoding Encoding => Encoding.Unicode;

    /// <summary>Returns null when the handle leads to a file or a pipe, whose reader expects the code page.</summary>
    public static ConsoleWriter? For(nint handle)
    {
        var screen = new SafeFileHandle(handle, ownsHandle: false);
        return WindowsConsole.IsConsole(screen) ? new ConsoleWriter(screen) : null;
    }

    public override void Write(char value) => WindowsConsole.Write(_screen, [value]);

    public override void Write(char[] buffer, int index, int count) => WindowsConsole.Write(_screen, buffer.AsSpan(index, count));

    public override void Write(ReadOnlySpan<char> buffer) => WindowsConsole.Write(_screen, buffer);

    public override void Write(string? value) => WindowsConsole.Write(_screen, value);
}
