namespace Tdkd.Broker.Hardening;

/// <summary>What the constructor in <c>Native/early-hardening.h</c> reports about its own work.</summary>
[Flags]
internal enum EarlyProtection
{
    None = 0,

    /// <summary>Core dumps are off, and the process is non-dumpable on Linux or refuses debuggers on macOS.</summary>
    ProcessProtected = 1,

    /// <summary>Every variable outside the allowlist was removed before the runtime started.</summary>
    EnvironmentSanitized = 2,

    Complete = ProcessProtected | EnvironmentSanitized,
}

/// <summary>The facts the startup check looks at, gathered from the kernel and not from the constructor's word alone.</summary>
/// <param name="HasKernelProtection">
/// On Linux, the process is non-dumpable, so no other process of the user may read its memory. On macOS, its signature keeps
/// foreign libraries out and allows no debugger; see <see cref="MacOS.MacProcess"/> for what that does not cover.
/// </param>
/// <param name="CoreLimit">Soft limit for the size of a core dump.</param>
/// <param name="VariableNames">Names of all environment variables of the process.</param>
/// <param name="Arguments">The command line without the program name.</param>
internal sealed record ProcessState(
    EarlyProtection Early,
    bool HasKernelProtection,
    ulong CoreLimit,
    IReadOnlyCollection<string> VariableNames,
    IReadOnlyList<string> Arguments);
