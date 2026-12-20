using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Hardening;

/// <summary>The C library calls that protect and inspect the process on Linux (x64 and arm64).</summary>
[SupportedOSPlatform("linux")]
internal static partial class LinuxProcess
{
    private const int GetDumpable = 3; // PR_GET_DUMPABLE
    private const int SetDumpable = 4; // PR_SET_DUMPABLE

    /// <summary>Zero when the process is non-dumpable; negative when the kernel refused to answer.</summary>
    public static int Dumpable => prctl(GetDumpable, 0, 0, 0, 0);

    public static uint EffectiveUserId => geteuid();

    /// <summary>Makes the memory unreadable for other processes of the same user and turns core dumps off.</summary>
    public static bool Protect() => prctl(SetDumpable, 0, 0, 0, 0) == 0 && UnixProcess.DisableCoreDumps();

    // prctl is variadic in C. All its arguments are integers, which both supported architectures pass in the same
    // registers as fixed arguments.
    [LibraryImport("libc", SetLastError = true)]
    private static partial int prctl(int option, nuint argument2, nuint argument3, nuint argument4, nuint argument5);

    [LibraryImport("libc")]
    private static partial uint geteuid();
}
