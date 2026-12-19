using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Client.Platform;

/// <summary>
/// The C library calls that tell who this process runs as. They only return numbers: a static binary has no name service
/// switch, so on Linux names come from <see cref="UnixAccounts"/>.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static partial class LibC
{
    // struct passwd on both architectures of macOS: two pointers come before the number.
    private const int UserEntrySize = 72;
    private const int UserIdOffset = 16;
    private const int UserTextSize = 64 * 1024;

    public static uint UserId => geteuid();

    /// <summary>Primary and supplementary groups of this process.</summary>
    public static IReadOnlyList<uint> GroupIds()
    {
        // With size 0 the call only returns the number of groups and leaves the list alone.
        uint unused = 0;
        var count = getgroups(0, ref unused);
        ThrowIfFailed(count);

        var supplementary = new uint[count];
        if (count > 0)
        {
            count = getgroups(count, ref supplementary[0]);
            ThrowIfFailed(count);
        }

        return [getegid(), .. supplementary.AsSpan(0, count)];
    }

    /// <summary>Asks the directory service. Returns null when it knows no such user.</summary>
    [SupportedOSPlatform("macos")]
    public static uint? FindUserId(string name)
    {
        var entry = new byte[UserEntrySize];
        var text = new byte[UserTextSize];
        var error = getpwnam_r(name, ref entry[0], ref text[0], UserTextSize, out var found);
        return error != 0 ? throw new Win32Exception(error)
            : found == 0 ? null
            : BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(UserIdOffset));
    }

    private static void ThrowIfFailed(int result)
    {
        if (result < 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("libc")]
    private static partial uint geteuid();

    [LibraryImport("libc")]
    private static partial uint getegid();

    // gid_t is an unsigned 32-bit integer on Linux and macOS.
    [LibraryImport("libc", SetLastError = true)]
    private static partial int getgroups(int size, ref uint list);

    [SupportedOSPlatform("macos")]
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int getpwnam_r(string name, ref byte entry, ref byte text, nuint size, out nint found);
}
