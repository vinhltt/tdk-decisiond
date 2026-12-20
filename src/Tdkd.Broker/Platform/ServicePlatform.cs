using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Platform;

/// <summary>Picks the service support of the system this program runs on.</summary>
internal static class ServicePlatform
{
    /// <summary>Where the programs for the whole system are, and the only place the service runs from.</summary>
    public static string ProgramFolder { get; } = ServicePaths.ProgramFolderFor(UserEnvironment.Current.Os);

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

    /// <summary>A command that has to be run with the rights of an administrator, as it is typed in a terminal of this system.</summary>
    public static string AdministratorCommand(string command) =>
        ServicePaths.AdministratorCommandFor(UserEnvironment.Current.Os, command);

    private static CommandException NotSupported() =>
        new("The broker service is not available on this system yet. Use 'tdkd-broker unlock' instead.");
}
