using System.Buffers.Binary;

namespace Tdkd.Broker.Terminal;

/// <summary>The keys that edit a line, as the user's terminal is set. A key that is switched off is null.</summary>
/// <param name="Literal">Takes the next character as it is.</param>
/// <param name="Ignored">Keys with a meaning that only a line that is shown needs.</param>
internal sealed record LineKeys(
    byte? EndOfInput, byte? Erase, byte? EraseWord, byte? EraseLine, byte? Literal, IReadOnlyList<byte> Ignored);

/// <summary>
/// The settings of a terminal as the raw bytes of <c>struct termios</c>, on Linux (x64, arm64) and macOS (x64, arm64).
/// </summary>
/// <remarks>
/// The structure is 60 bytes with 32-bit flags on Linux and 72 bytes with 64-bit flags on macOS. The local flags are the
/// fourth flag field on both. Both are little-endian, so the low 32 bits, which hold every flag used here, come first.
/// </remarks>
internal sealed class TerminalSettings(byte[] attributes)
{
    /// <summary>Enough for the structure of either system.</summary>
    public const int Size = 128;

    private const uint Echo = 0x8; // ECHO on both systems

    private static readonly Layout Fields = OperatingSystem.IsMacOS()
        ? new Layout
        {
            LocalFlags = 3 * sizeof(ulong),
            Characters = 4 * sizeof(ulong),
            LineByLine = 0x100, // ICANON
            MoreKeys = 0x400, // IEXTEN
            SwitchedOff = 0xFF, // _POSIX_VDISABLE
            EndOfInput = 0,
            Erase = 3,
            EraseWord = 4,
            EraseLine = 5,
            Literal = 14,
            Minimum = 16,
            Time = 17,
            Suspend = [10, 11], // VSUSP, VDSUSP
            Ignored = [6, 15, 18], // VREPRINT, VDISCARD, VSTATUS
        }
        : new Layout
        {
            LocalFlags = 3 * sizeof(uint),
            Characters = 4 * sizeof(uint) + 1, // after c_line
            LineByLine = 0x2,
            MoreKeys = 0x8000,
            SwitchedOff = 0,
            EndOfInput = 4,
            Erase = 2,
            EraseWord = 14,
            EraseLine = 3,
            Literal = 15,
            Minimum = 6,
            Time = 5,
            Suspend = [10],
            Ignored = [12],
        };

    public byte[] Attributes { get; } = attributes;

    public LineKeys Keys => new(
        Key(Fields.EndOfInput),
        Key(Fields.Erase),
        Key(Fields.EraseWord),
        Key(Fields.EraseLine),
        Key(Fields.Literal),
        [.. Fields.Suspend.Concat(Fields.Ignored).Select(Key).OfType<byte>()]);

    /// <summary>
    /// Returns the settings with which the terminal shows nothing and hands over every byte at once, so that the reader
    /// edits the line. Ctrl-C and Ctrl-\ still end the program. The key that suspends it arrives as a byte, because the
    /// terminal would drop what was typed before it.
    /// </summary>
    public TerminalSettings ForOwnLineEditing()
    {
        var changed = (byte[])Attributes.Clone();
        var flags = changed.AsSpan(Fields.LocalFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(
            flags, BinaryPrimitives.ReadUInt32LittleEndian(flags) & ~(Echo | Fields.LineByLine | Fields.MoreKeys));

        var characters = changed.AsSpan(Fields.Characters);
        characters[Fields.Minimum] = 1;
        characters[Fields.Time] = 0;
        foreach (var key in Fields.Suspend)
        {
            characters[key] = Fields.SwitchedOff;
        }

        return new TerminalSettings(changed);
    }

    private byte? Key(int index)
    {
        var key = Attributes[Fields.Characters + index];
        return key == Fields.SwitchedOff ? null : key;
    }

    /// <summary>Offsets of the fields in bytes, and the numbers of the control characters within theirs.</summary>
    private sealed record Layout
    {
        public required int LocalFlags { get; init; }
        public required int Characters { get; init; }
        public required uint LineByLine { get; init; }
        public required uint MoreKeys { get; init; }
        public required byte SwitchedOff { get; init; }
        public required int EndOfInput { get; init; }
        public required int Erase { get; init; }
        public required int EraseWord { get; init; }
        public required int EraseLine { get; init; }
        public required int Literal { get; init; }
        public required int Minimum { get; init; }
        public required int Time { get; init; }
        public required int[] Suspend { get; init; }
        public required int[] Ignored { get; init; }
    }
}
