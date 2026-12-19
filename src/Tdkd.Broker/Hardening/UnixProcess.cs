using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Hardening;

/// <summary>The C library calls about this process that are the same on Linux and macOS.</summary>
[UnsupportedOSPlatform("windows")]
internal static partial class UnixProcess
{
    private const int CoreLimitResource = 4; // RLIMIT_CORE on both systems

    /// <summary>The soft core dump limit, or the largest value when it cannot be read, so that a failure is never mistaken for zero.</summary>
    public static ulong CoreLimit => getrlimit(CoreLimitResource, out var limit) == 0 ? limit.Soft : ulong.MaxValue;

    public static bool DisableCoreDumps()
    {
        var noCore = new ResourceLimit { Soft = 0, Hard = 0 };
        return setrlimit(CoreLimitResource, in noCore) == 0;
    }

    /// <summary>Removes the permissions of group and others from every file and socket the process creates from now on.</summary>
    public static void CreateFilesForOwnerOnly() => _ = umask(0b000_111_111);

    [StructLayout(LayoutKind.Sequential)]
    private struct ResourceLimit
    {
        public ulong Soft;
        public ulong Hard;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getrlimit(int resource, out ResourceLimit limit);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setrlimit(int resource, in ResourceLimit limit);

    // mode_t has 16 bits on macOS and 32 bits on Linux. Both pass it in a whole register.
    [LibraryImport("libc")]
    private static partial uint umask(uint mask);
}
