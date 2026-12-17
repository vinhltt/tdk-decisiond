namespace Tdkd.Broker.Hardening;

/// <summary>What the constructor in <c>Native/early-hardening.c</c> reports about its own work.</summary>
[Flags]
internal enum EarlyProtection
{
    None = 0,

    /// <summary>The process is non-dumpable and core dumps are off.</summary>
    ProcessProtected = 1,

    /// <summary>Every variable outside the allowlist was removed before the runtime started.</summary>
    EnvironmentSanitized = 2,

    Complete = ProcessProtected | EnvironmentSanitized,
}

/// <summary>The facts the startup check looks at, gathered from the kernel and not from the constructor's word alone.</summary>
/// <param name="Dumpable">Result of <c>prctl(PR_GET_DUMPABLE)</c>; zero when no other process may read the memory.</param>
/// <param name="CoreLimit">Soft limit for the size of a core dump.</param>
/// <param name="VariableNames">Names of all environment variables of the process.</param>
/// <param name="Arguments">The command line without the program name.</param>
internal sealed record ProcessState(
    EarlyProtection Early,
    int Dumpable,
    ulong CoreLimit,
    IReadOnlyCollection<string> VariableNames,
    IReadOnlyList<string> Arguments);
