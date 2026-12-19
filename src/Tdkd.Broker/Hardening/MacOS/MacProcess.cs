using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Hardening.MacOS;

/// <summary>What the kernel of macOS enforces for this process because of the signature of the program.</summary>
/// <remarks>
/// Together with the constructor in <c>Native/early-hardening-macos.c</c>, this keeps out debuggers, core dumps and libraries
/// that a variable names. It does not keep out a program of the same user that may debug other programs and asks for the
/// memory directly: on a machine whose system integrity protection is off, such a program reads the keys. Only the broker
/// service, which runs under an account of its own, prevents that.
/// </remarks>
internal static partial class MacProcess
{
    private const uint ReadStatus = 0; // CS_OPS_STATUS

    private const uint AllowsDebuggers = 0x4; // CS_GET_TASK_ALLOW
    private const uint RefusesForeignLibraries = 0x2000; // CS_REQUIRE_LV
    private const uint HardenedRuntime = 0x10000; // CS_RUNTIME
    private const uint WasDebugged = 0x10000000; // CS_DEBUGGED, after which the kernel checks no page any more

    /// <summary>False as well when the kernel refused to answer.</summary>
    [SupportedOSPlatform("macos")]
    public static bool HasStrictSignature =>
        csops(Environment.ProcessId, ReadStatus, out var flags, sizeof(uint)) == 0 && IsStrict(flags);

    internal static bool IsStrict(uint flags) =>
        (flags & (HardenedRuntime | RefusesForeignLibraries | AllowsDebuggers | WasDebugged))
            == (HardenedRuntime | RefusesForeignLibraries);

    [SupportedOSPlatform("macos")]
    [LibraryImport("libc")]
    private static partial int csops(int process, uint operation, out uint result, nuint size);
}
