using System.Runtime.Versioning;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>The facts the startup check looks at, asked from the system and not from the launcher.</summary>
/// <param name="IsClosed">Other programs of the user may only see the process, wait for it and end it.</param>
/// <param name="KeepsThreadsClosed">New threads are closed as well, and the token that decides this cannot be changed.</param>
/// <param name="PrefersSystemLibraries">A library next to the program does not take the place of one of the system.</param>
/// <param name="VariableNames">Names of all environment variables of the process.</param>
internal sealed record WindowsProcessState(
    bool IsClosed, bool KeepsThreadsClosed, bool PrefersSystemLibraries, IReadOnlyCollection<string> VariableNames)
{
    /// <summary>The settings of a process that decide which libraries Windows loads into it.</summary>
    public const int ImageLoadPolicy = 10; // ProcessImageLoadPolicy

    /// <summary>None from a network share, and for each name the one in the system folder before any other.</summary>
    public const uint LocalAndSystemFirst = 0x1 | 0x4; // NoRemoteImages, PreferSystem32Images

    [SupportedOSPlatform("windows")]
    public static WindowsProcessState Read()
    {
        SystemCalls.Require(SystemCalls.GetProcessMitigationPolicy(
            SystemCalls.GetCurrentProcess(), ImageLoadPolicy, out var flags, sizeof(uint)));
        return new WindowsProcessState(
            AccessList.ProtectsThisProcess(),
            AccessList.ProtectsThisToken(),
            (flags & LocalAndSystemFirst) == LocalAndSystemFirst,
            ProcessHardening.CurrentVariableNames());
    }

    /// <summary>Compares the state with what the broker needs before it may hold a key.</summary>
    /// <param name="startsPrograms">The command holds no secret and starts programs, so its threads are not closed.</param>
    /// <exception cref="UnsafeEnvironmentException">A protection is missing. The message never holds a variable's value.</exception>
    public void Check(bool startsPrograms)
    {
        if (!IsClosed || !(KeepsThreadsClosed || startsPrograms) || !PrefersSystemLibraries)
        {
            throw new UnsafeEnvironmentException(
                "The process is not protected against other programs of this user, so it will not hold keys. "
                + "Start tdkd-broker from a terminal, and not through a program that sets TDKD_LAUNCHER_HANDLE.");
        }

        var unexpected = WindowsEnvironment.UnexpectedNames(VariableNames, []);
        if (unexpected.Count > 0)
        {
            throw new UnsafeEnvironmentException(
                $"The environment was not cleaned before the program started ({unexpected.Count} unexpected variables), "
                + "so settings in it may already have taken effect");
        }
    }
}
