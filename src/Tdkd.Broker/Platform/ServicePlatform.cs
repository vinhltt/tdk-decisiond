using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Update;
using Tdkd.Contracts;

namespace Tdkd.Broker.Platform;

/// <summary>Picks the service support of the system this program runs on.</summary>
internal static class ServicePlatform
{
    /// <summary>
    /// Where the install script puts the programs for the whole system, and the only place the service runs from. On many Macs
    /// <c>/usr/local/bin</c> belongs to the user who installed Homebrew, so it is not used there.
    /// </summary>
    public static string ProgramFolder { get; } =
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "tdkd")
            : OperatingSystem.IsMacOS() ? "/opt/tdkd/bin" : "/usr/local/bin";

    /// <summary>Returns null when this build cannot install a service on this system.</summary>
    public static IServiceManager? FindManager() =>
        OperatingSystem.IsLinux() ? new SystemdServiceManager()
        : OperatingSystem.IsMacOS() ? new LaunchdServiceManager()
        : null;

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceManager Manager() => FindManager() ?? throw NotSupported();

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceRuntime Runtime() =>
        OperatingSystem.IsLinux() ? new SystemdServiceRuntime()
        : OperatingSystem.IsMacOS() ? new LaunchdServiceRuntime()
        : throw NotSupported();

    /// <summary>A command that has to be run with the rights of an administrator, as it is typed in a terminal.</summary>
    /// <remarks>
    /// With the whole path on macOS: sudo looks for a program in the folders of the caller there, and the first one is often
    /// a folder that every program of that user can write to.
    /// </remarks>
    public static string AdministratorCommand(string command) =>
        OperatingSystem.IsWindows() ? $"tdkd-broker {command}"
        : OperatingSystem.IsMacOS() ? $"sudo {ProgramFolder}/tdkd-broker {command}"
        : $"sudo tdkd-broker {command}";

    /// <summary>
    /// For a command that runs as root. If another user can change its program, or a folder above it, it may not be the program
    /// that was installed. The check helps while nobody has replaced it, and keeps people from getting used to such a place.
    /// </summary>
    /// <exception cref="CommandException">Somebody other than root can replace the program.</exception>
    public static void RequireProtectedProgram(string program)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            WriteAccess.RequireExclusiveWithParents(program);
        }
        catch (CommandException)
        {
            throw new CommandException(
                $"This command runs as root, but other users can replace its program {program}. Nothing was changed. Install the "
                + "programs for the whole system with the install script and '--system', and run the command as "
                + $"'sudo {ProgramFolder}/tdkd-broker'.",
                ExitCodes.UnsafeEnvironment);
        }
    }

    private static CommandException NotSupported() =>
        new("The broker service is not available on this system yet. Use 'tdkd-broker unlock' instead.");
}
