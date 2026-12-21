using Tdkd.Contracts.Protocol;

namespace Tdkd.Contracts.Configuration;

/// <summary>
/// Locations of the broker service. They are the same for every user and depend on no variable, so nobody can point the
/// service or a command that runs as an administrator somewhere else.
/// </summary>
/// <param name="SettingsDirectory">Who may use the service. Only administrators can write there; everyone can read it.</param>
/// <param name="DataDirectory">Vault, wrapped identity, used budget and audit log. Only the account of the service can read it.</param>
/// <param name="RuntimeDirectory">Holds the broker socket; not used on Windows, where the broker listens on a pipe.</param>
public sealed record ServicePaths(string SettingsDirectory, string DataDirectory, string RuntimeDirectory)
{
    private const string AppName = "tdkd";

    public static ServicePaths For(OsFamily os) => os switch
    {
        OsFamily.Windows => ForWindows(
            $@"{Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)}\{AppName}"),
        OsFamily.MacOS => new(
            $"/Library/Application Support/{AppName}",
            $"/Library/Application Support/{AppName}/data",
            // Not below /var/run, which is empty after every start of the machine, and launchd makes no folder for a job.
            $"/Library/Application Support/{AppName}/run"),
        _ => new($"/etc/{AppName}", $"/var/lib/{AppName}", $"/run/{AppName}"),
    };

    /// <summary>What an administrator types to start the service again, whatever state it is in. On Windows it is for PowerShell.</summary>
    public static string RestartCommandFor(OsFamily os) => os switch
    {
        OsFamily.Windows => $"Restart-Service {BrokerAddress.WindowsServiceName}",

        // The commands of launchd differ for a job that runs, one that was stopped and one that was switched off.
        OsFamily.MacOS => AdministratorCommandFor(os, "service install"),
        _ => "sudo systemctl restart tdkd-broker",
    };

    /// <summary>
    /// Where the install script puts the programs for the whole system, and the only place the service runs from. On many Macs
    /// <c>/usr/local/bin</c> belongs to the user who installed Homebrew, so it is not used there.
    /// </summary>
    public static string ProgramFolderFor(OsFamily os) => os switch
    {
        // Asked from Windows, because a variable is only what the caller says.
        OsFamily.Windows => $@"{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)}\{AppName}",
        OsFamily.MacOS => "/opt/tdkd/bin",
        _ => "/usr/local/bin",
    };

    /// <summary>A command of the broker that has to be run with the rights of an administrator, as it is typed in a terminal.</summary>
    /// <remarks>
    /// With the whole path on macOS and Windows: there the short name is looked for in the folders of the caller, and the first
    /// ones are often folders that every program of that user can write to. Whoever can replace a copy there would get the
    /// rights. On Windows the command is one for PowerShell.
    /// </remarks>
    public static string AdministratorCommandFor(OsFamily os, string command) => os switch
    {
        OsFamily.Windows => $"& \"{ProgramFolderFor(os)}\\tdkd-broker.exe\" {command}",
        OsFamily.MacOS => $"sudo {ProgramFolderFor(os)}/tdkd-broker {command}",
        _ => $"sudo tdkd-broker {command}",
    };

    private static ServicePaths ForWindows(string root) => new(root, $@"{root}\data", $@"{root}\run");
}
