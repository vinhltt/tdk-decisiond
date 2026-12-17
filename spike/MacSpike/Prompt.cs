using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MacSpike;

/// <summary>
/// Reads a secret from the terminal in two ways: as the product does now, where the kernel assembles the line, and with a
/// line editor of its own, which has no limit from the kernel.
/// </summary>
internal static partial class Prompt
{
    private const int MaxSecretBytes = 4000;

    private static readonly bool IsMac = OperatingSystem.IsMacOS();

    // struct termios: offsets and flag values differ between the systems.
    private static readonly int LocalFlags = IsMac ? 24 : 12;
    private static readonly int ControlCharacters = IsMac ? 32 : 17;
    private static readonly uint Canonical = IsMac ? 0x100u : 0x2u;
    private static readonly uint Extended = IsMac ? 0x400u : 0x8000u;
    private static readonly int Minimum = IsMac ? 16 : 6;
    private static readonly int Time = IsMac ? 17 : 5;
    private static readonly int EndOfInput = IsMac ? 0 : 4;
    private static readonly int Erase = IsMac ? 3 : 2;
    private static readonly int EraseWord = IsMac ? 4 : 14;
    private static readonly int EraseLine = IsMac ? 5 : 3;
    private const int Suspend = 10; // VSUSP on both systems
    private const int DelayedSuspend = 11; // VDSUSP, macOS only
    private static readonly byte Disabled = IsMac ? (byte)0xFF : (byte)0; // _POSIX_VDISABLE
    private const uint Echo = 0x8;

    public static int Run(IReadOnlyDictionary<string, string> options)
    {
        using var device = new SafeFileHandle(open("/dev/tty", 2), ownsHandle: true);
        if (device.IsInvalid)
        {
            Console.WriteLine("no terminal");
            return 1;
        }

        var original = new byte[128];
        Check(tcgetattr(device, ref original[0]));
        var changed = (byte[])original.Clone();
        var isRaw = options["--mode"] == "own-editor";
        var flags = BitConverter.ToUInt32(changed, LocalFlags) & ~Echo;
        if (isRaw)
        {
            // Without IEXTEN, Ctrl-V and Ctrl-O have no special meaning. ISIG stays, so Ctrl-C still ends the program.
            flags &= ~(Canonical | Extended);
            changed[ControlCharacters + Minimum] = 1;
            changed[ControlCharacters + Time] = 0;

            // Ctrl-Z would make the kernel drop what was typed before it. Switched off, it arrives as a byte.
            changed[ControlCharacters + Suspend] = Disabled;
            if (IsMac)
            {
                changed[ControlCharacters + DelayedSuspend] = Disabled;
            }
        }

        BitConverter.TryWriteBytes(changed.AsSpan(LocalFlags), flags);

        var restore = new List<PosixSignalRegistration>();
        foreach (var signal in (PosixSignal[])[PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT])
        {
            restore.Add(PosixSignalRegistration.Create(signal, _ => tcsetattr(device, 2, ref original[0])));
        }

        restore.Add(PosixSignalRegistration.Create(PosixSignal.SIGTSTP, context => context.Cancel = true));
        Check(tcsetattr(device, 2, ref changed[0]));
        string outcome;
        try
        {
            Write(device, "Secret: "u8);
            outcome = isRaw ? ReadWithOwnEditor(device, original) : ReadCanonical(device);
            if (isRaw)
            {
                // The kernel shows the line end only when it assembles the line.
                Write(device, "\n"u8);
            }
        }
        finally
        {
            Check(tcsetattr(device, 2, ref original[0]));
            restore.ForEach(registration => registration.Dispose());
        }

        File.WriteAllText(options["--out"], outcome);
        Early.Ready();
        return 0;
    }

    private static string ReadCanonical(SafeFileHandle device)
    {
        var buffer = new byte[65536];
        var length = 0;
        while (length < buffer.Length)
        {
            var count = read(device, ref buffer[length], (nuint)(buffer.Length - length));
            Check((int)count);
            var end = buffer.AsSpan(length, (int)count).IndexOf((byte)'\n');
            if (end >= 0)
            {
                return Describe(buffer.AsSpan(0, length + end));
            }

            if (count == 0)
            {
                return length == 0 ? "cancelled" : Describe(buffer.AsSpan(0, length));
            }

            length += (int)count;
        }

        return "too-long";
    }

    private static string ReadWithOwnEditor(SafeFileHandle device, byte[] settings)
    {
        var line = GC.AllocateArray<byte>(MaxSecretBytes, pinned: true);
        var input = GC.AllocateArray<byte>(512, pinned: true);
        var length = 0;
        var isTooLong = false;
        try
        {
            while (true)
            {
                var count = (int)read(device, ref input[0], (nuint)input.Length);
                Check(count);
                if (count == 0)
                {
                    return "cancelled"; // The terminal is gone.
                }

                foreach (var typed in input.AsSpan(0, count))
                {
                    if (typed is (byte)'\n' or (byte)'\r')
                    {
                        return isTooLong ? "too-long" : Describe(line.AsSpan(0, length));
                    }

                    if (typed == settings[ControlCharacters + EndOfInput])
                    {
                        // As the kernel does it: at the start of a line the input ends, later the line is taken as it is.
                        return length == 0 && !isTooLong ? "cancelled" : isTooLong ? "too-long" : Describe(line.AsSpan(0, length));
                    }

                    if (typed == settings[ControlCharacters + Erase] || typed is 0x7F or 0x08)
                    {
                        // A character of several bytes goes as a whole.
                        while (length > 0 && (line[--length] & 0xC0) == 0x80)
                        {
                        }
                    }
                    else if (typed == settings[ControlCharacters + EraseLine] || typed == settings[ControlCharacters + EraseWord])
                    {
                        length = 0;
                        isTooLong = false;
                    }
                    else if (typed == settings[ControlCharacters + Suspend])
                    {
                        continue;
                    }
                    else if (length == line.Length)
                    {
                        // Keep reading to the line end, so that the rest of a pasted text does not reach the shell.
                        isTooLong = true;
                    }
                    else
                    {
                        line[length++] = typed;
                    }
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(line);
            CryptographicOperations.ZeroMemory(input);
        }
    }

    private static string Describe(ReadOnlySpan<byte> line) =>
        $"line length={line.Length} sha256={Convert.ToHexStringLower(SHA256.HashData(line))[..16]}";

    private static void Write(SafeFileHandle device, ReadOnlySpan<byte> bytes) =>
        Check((int)write(device, ref MemoryMarshal.GetReference(bytes), (nuint)bytes.Length));

    private static void Check(int result)
    {
        if (result < 0)
        {
            throw new IOException(Marshal.GetLastPInvokeErrorMessage());
        }
    }

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint read(SafeFileHandle device, ref byte buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint write(SafeFileHandle device, ref byte buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int tcgetattr(SafeFileHandle device, ref byte attributes);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int tcsetattr(SafeFileHandle device, int when, ref byte attributes);
}
