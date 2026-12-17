using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;

namespace Tdkd.Broker.Platform;

/// <summary>Picks the service support of the system this program runs on.</summary>
internal static class ServicePlatform
{
    /// <summary>Returns null when this build cannot install a service on this system.</summary>
    public static IServiceManager? FindManager() => OperatingSystem.IsLinux() ? new SystemdServiceManager() : null;

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceManager Manager() => FindManager() ?? throw NotSupported();

    /// <exception cref="CommandException">This build has no service support for this system.</exception>
    public static IServiceRuntime Runtime() =>
        OperatingSystem.IsLinux() ? new SystemdServiceRuntime() : throw NotSupported();

    /// <summary>A command that has to be run with the rights of an administrator, as it is typed in a terminal.</summary>
    public static string AdministratorCommand(string command) =>
        OperatingSystem.IsWindows() ? $"tdkd-broker {command}" : $"sudo tdkd-broker {command}";

    private static CommandException NotSupported() =>
        new("The broker service is not available on this system yet. Use 'tdkd-broker unlock' instead.");
}
