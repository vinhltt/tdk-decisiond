using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;
using Tdkd.Broker.Platform.Windows;

namespace Tdkd.Broker.Platform;

/// <summary>Picks the service support of the system this program runs on.</summary>
internal static class ServicePlatform
{
    /// <summary>Returns null when this build cannot install a service on this system.</summary>
    public static IServiceManager? FindManager() =>
        OperatingSystem.IsLinux() ? new SystemdServiceManager()
        : OperatingSystem.IsWindows() ? new WindowsServiceManager()
        : null;

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceManager Manager() => FindManager() ?? throw NotSupported();

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceRuntime Runtime() =>
        OperatingSystem.IsLinux() ? new SystemdServiceRuntime()
        : OperatingSystem.IsWindows() ? new WindowsServiceRuntime()
        : throw NotSupported();

    /// <summary>A command that has to be run with the rights of an administrator, as it is typed in a terminal.</summary>
    /// <remarks>
    /// On Windows it names the whole path, for PowerShell. The short name could find a copy in a folder of the user, and
    /// whoever can replace that one would get the rights.
    /// </remarks>
    public static string AdministratorCommand(string command) => OperatingSystem.IsWindows()
        ? $"& \"{Path.Combine(WindowsServiceManager.ProgramFolder, "tdkd-broker.exe")}\" {command}"
        : $"sudo tdkd-broker {command}";

    private static CommandException NotSupported() =>
        new("The broker service is not available on this system yet. Use 'tdkd-broker unlock' instead.");
}
