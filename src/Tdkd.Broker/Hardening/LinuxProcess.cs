using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Hardening;

/// <summary>The C library calls that protect and inspect the process on Linux (x64 and arm64).</summary>
[SupportedOSPlatform("linux")]
internal static partial class LinuxProcess
{
    private const int GetDumpable = 3; // PR_GET_DUMPABLE
    private const int SetDumpable = 4; // PR_SET_DUMPABLE
    private const int CoreLimitResource = 4; // RLIMIT_CORE

    /// <summary>Zero when the process is non-dumpable; negative when the kernel refused to answer.</summary>
    public static int Dumpable => prctl(GetDumpable, 0, 0, 0, 0);

    /// <summary>The soft core dump limit, or the largest value when it cannot be read, so that a failure is never mistaken for zero.</summary>
    public static ulong CoreLimit => getrlimit(CoreLimitResource, out var limit) == 0 ? limit.Soft : ulong.MaxValue;

    public static uint EffectiveUserId => geteuid();

    /// <summary>Makes the memory unreadable for other processes of the same user and turns core dumps off.</summary>
    public static bool Protect()
    {
        var noCore = new ResourceLimit { Soft = 0, Hard = 0 };
        return prctl(SetDumpable, 0, 0, 0, 0) == 0 && setrlimit(CoreLimitResource, in noCore) == 0;
    }

    /// <summary>Removes the permissions of group and others from every file and socket the process creates from now on.</summary>
    public static void CreateFilesForOwnerOnly() => _ = umask(0b000_111_111);

    [StructLayout(LayoutKind.Sequential)]
    private struct ResourceLimit
    {
        public ulong Soft;
        public ulong Hard;
    }

    // prctl is variadic in C. All its arguments are integers, which both supported architectures pass in the same
    // registers as fixed arguments.
    [LibraryImport("libc", SetLastError = true)]
    private static partial int prctl(int option, nuint argument2, nuint argument3, nuint argument4, nuint argument5);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getrlimit(int resource, out ResourceLimit limit);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setrlimit(int resource, in ResourceLimit limit);

    [LibraryImport("libc")]
    private static partial uint geteuid();

    [LibraryImport("libc")]
    private static partial uint umask(uint mask);
}
