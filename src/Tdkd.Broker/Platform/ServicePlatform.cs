using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Platform.Windows;

namespace Tdkd.Broker.Platform;

/// <summary>Picks the service support of the system this program runs on.</summary>
internal static class ServicePlatform
{
    /// <summary>
    /// Where the install script puts the programs for the whole system, and the only place the service runs from. On many Macs
    /// <c>/usr/local/bin</c> belongs to the user who installed Homebrew, so it is not used there.
    /// </summary>
    public static string ProgramFolder { get; } =
        OperatingSystem.IsWindows() ? WindowsServiceManager.ProgramFolder
        : OperatingSystem.IsMacOS() ? "/opt/tdkd/bin"
        : "/usr/local/bin";

    /// <summary>Returns null when this build cannot install a service on this system.</summary>
    public static IServiceManager? FindManager() =>
        OperatingSystem.IsLinux() ? new SystemdServiceManager()
        : OperatingSystem.IsMacOS() ? new LaunchdServiceManager()
        : OperatingSystem.IsWindows() ? new WindowsServiceManager()
        : null;

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceManager Manager() => FindManager() ?? throw NotSupported();

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceRuntime Runtime() =>
        OperatingSystem.IsLinux() ? new SystemdServiceRuntime()
        : OperatingSystem.IsMacOS() ? new LaunchdServiceRuntime()
        : OperatingSystem.IsWindows() ? new WindowsServiceRuntime()
        : throw NotSupported();

    /// <summary>A command that has to be run with the rights of an administrator, as it is typed in a terminal.</summary>
    /// <remarks>
    /// With the whole path on macOS and Windows: there the short name is looked for in the folders of the caller, and the first
    /// ones are often folders that every program of that user can write to. Whoever can replace a copy there would get the
    /// rights. On Windows the command is one for PowerShell.
    /// </remarks>
    public static string AdministratorCommand(string command) =>
        OperatingSystem.IsWindows() ? $"& \"{Path.Combine(ProgramFolder, "tdkd-broker.exe")}\" {command}"
        : OperatingSystem.IsMacOS() ? $"sudo {ProgramFolder}/tdkd-broker {command}"
        : $"sudo tdkd-broker {command}";

    private static CommandException NotSupported() =>
        new("The broker service is not available on this system yet. Use 'tdkd-broker unlock' instead.");
}
