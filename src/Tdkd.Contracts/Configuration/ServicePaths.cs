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

    /// <summary>
    /// What an administrator types to start the service again, whatever state it is in. Not for Windows, where it is a command of
    /// PowerShell and the client does not know whether there is a service.
    /// </summary>
    public static string RestartCommandFor(OsFamily os) => os switch
    {
        OsFamily.Windows => throw new PlatformNotSupportedException(),

        // The commands of launchd differ for a job that runs, one that was stopped and one that was switched off.
        OsFamily.MacOS => "sudo /opt/tdkd/bin/tdkd-broker service install",
        _ => "sudo systemctl restart tdkd-broker",
    };

    private static ServicePaths ForWindows(string root) => new(root, $@"{root}\data", $@"{root}\run");
}
