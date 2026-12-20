using System.Runtime.Versioning;
using System.Security.Principal;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Hardening.Windows;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>The broker while the service manager of Windows runs it.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsServiceRuntime : IServiceRuntime
{
    private readonly ServiceFiles _files = new(ServicePaths.For(OsFamily.Windows));

    public ServicePaths Paths => _files.Paths;

    public IIdentitySource Identity => new ServiceIdentitySource(() => ServiceIdentity.Read(_files.IdentityFile));

    /// <summary>
    /// Besides the connection to the service manager, the account matters: whoever reconfigured the service to run as the
    /// system would give the broker rights it must not have.
    /// </summary>
    public void RequireServiceProcess()
    {
        if (!WindowsServiceHost.IsConnected || BrokerPipe.OwnAccount != ServiceFiles.Service)
        {
            throw new CommandException(
                "Only the service manager of Windows runs this command, and only under the account of the service. To repair the "
                + $"service, run '{ServicePlatform.AdministratorCommand("service install")}'.",
                ExitCodes.UnsafeEnvironment);
        }

        WindowsStartup.ProtectServiceProcess();
    }

    public IBrokerListener Listen() => PipeListener.Claim(
        BrokerAddress.ForService(OsFamily.Windows).Location, ReadAllowedUsers(_files.AllowedUsersFile));

    public void ReportServing(Action stop) => WindowsServiceHost.ReportServing(stop);

    /// <exception cref="CommandException">The list is missing or damaged, or somebody else than an administrator can change it.</exception>
    internal static IReadOnlyList<SecurityIdentifier> ReadAllowedUsers(string path)
    {
        try
        {
            WriteAccess.RequireAdministratorsOnly(path);

            // An account of another system is as wrong here as any other text.
            return [.. AllowedUsers.Parse(File.ReadAllText(path)).Select(account => new SecurityIdentifier(account))];
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            throw new CommandException(
                $"{path} does not say who may use the service. Write it again with "
                + $"'{ServicePlatform.AdministratorCommand("service install --user <name>")}'.",
                ExitCodes.InvalidUsage);
        }
    }
}
