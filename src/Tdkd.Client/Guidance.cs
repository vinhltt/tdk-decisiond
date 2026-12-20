using Tdkd.Contracts.Configuration;

namespace Tdkd.Client;

/// <summary>
/// What an agent should do when only the user can help and no broker answered. The wording names the user and their own
/// terminal, because an agent must never run a <c>tdkd-broker</c> command itself.
/// </summary>
internal static class Guidance
{
    public const string Unlock = "Ask the user to run 'tdkd-broker unlock' in their own terminal";

    public static string RestartService(OsFamily os) =>
        $"Ask the user to run '{ServicePaths.RestartCommandFor(os)}' in {AdministratorTerminal(os)}, which starts the service "
        + "again, or 'tdkd-broker unlock' for a broker of their own";

    /// <summary>Where a command for an administrator is typed. The commands for Linux and macOS ask for the password themselves.</summary>
    public static string AdministratorTerminal(OsFamily os) => os == OsFamily.Windows
        ? "a PowerShell that was started with \"Run as administrator\""
        : "their own terminal";
}
