using Tdkd.Broker.Platform;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Vault;

namespace Tdkd.Broker.Commands;

/// <summary>Which vault a command works on.</summary>
internal enum VaultChoice
{
    /// <summary>The one of the user who runs the command.</summary>
    Users,

    /// <summary>The one of the broker service.</summary>
    Services,

    /// <summary>The one of the broker service, which is created when there is none. For commands a new vault starts with.</summary>
    NewOrServices,
}

/// <summary>
/// An open vault together with the rights it takes to use it: the user's own, opened with the passphrase, or the one of the
/// service, opened with its identity and the rights of its account.
/// </summary>
internal sealed class VaultAccess : IDisposable
{
    private readonly IDisposable? _rights;

    private VaultAccess(IVaultSession session, IDisposable? rights)
    {
        Session = session;
        _rights = rights;
    }

    public IVaultSession Session { get; }

    /// <param name="acceptOlder">Only the command that accepts a rollback goes on with an older vault.</param>
    /// <exception cref="VaultException">The vault cannot be opened or was rolled back.</exception>
    /// <exception cref="CommandException">The service is not installed, or this process may not change it.</exception>
    public static VaultAccess Open(
        CommandEnvironment environment, IUserTerminal terminal, VaultChoice choice, bool acceptOlder = false)
    {
        if (choice == VaultChoice.Users)
        {
            return new VaultAccess(OpenVault.Unlock(environment, terminal, acceptOlder), null);
        }

        var service = environment.Service();
        service.RequireInstalled(environment.Program);
        if (!service.HasVault)
        {
            if (choice != VaultChoice.NewOrServices)
            {
                throw new VaultException(
                    VaultError.NotFound,
                    "The service has no vault yet. Store a key with "
                    + $"'{ServicePlatform.AdministratorCommand("provision --profile <name> --provider <provider>")}'.");
            }

            Create(environment, service);
            if (service.ReadState().Identity == IdentityProtection.FilePermissions)
            {
                terminal.WriteParagraph(
                    "This machine cannot encrypt what opens the vault of the service, so it is in a file that only the service "
                    + "and an administrator can read. A copy of the disk would open the vault.");
            }
        }

        return OpenServices(environment, service, acceptOlder);
    }

    public void Dispose()
    {
        Session.Dispose();
        _rights?.Dispose();
    }

    private static VaultAccess OpenServices(CommandEnvironment environment, IServiceManager service, bool acceptOlder)
    {
        // Before the rights change, because decrypting it may take those of an administrator.
        var identity = service.ReadIdentity();
        IDisposable? rights = null;
        try
        {
            rights = service.ActAsService();
            var session = environment.OpenServiceStore(service.Paths).OpenWithIdentity(identity);
            return new VaultAccess(
                acceptOlder
                    ? session
                    : OpenVault.RefuseRollback(
                        session, ServicePlatform.AdministratorCommand($"vault accept-rollback {ServiceOption.OptionName}")),
                rights);
        }
        catch
        {
            rights?.Dispose();
            throw;
        }
        finally
        {
            SecretBytes.Zero(identity);
        }
    }

    /// <summary>
    /// Creates an empty vault and hands its identity to the system. There is no recovery key: whoever administers the
    /// machine can store the keys again, and a second way into the vault would only be one more thing to protect.
    /// </summary>
    private static void Create(CommandEnvironment environment, IServiceManager service)
    {
        NewVault created;
        using (service.ActAsService())
        {
            created = environment.OpenServiceStore(service.Paths).CreateWithIdentity(withRecovery: false);
        }

        using (created)
        {
            try
            {
                service.StoreIdentity(created.Identity);
            }
            catch
            {
                // Nothing can open it, and while it exists no other one is created.
                using (service.ActAsService())
                {
                    File.Delete(Path.Combine(service.Paths.DataDirectory, VaultStore.FileName));
                }

                throw;
            }
        }
    }
}

/// <summary>What a command checks before it changes the service.</summary>
internal static class ServiceChecks
{
    /// <param name="program">The program that runs the command.</param>
    /// <exception cref="CommandException">This process may not change the service.</exception>
    public static void RequireAdministrator(this IServiceManager service, string program)
    {
        // First, so that nobody is told to give more rights to a program that should not have them.
        service.RequireTrustedProgram(program);
        if (!service.IsAdministrator)
        {
            throw new CommandException(
                OperatingSystem.IsWindows()
                    ? "Only an administrator can change the broker service. Run the command again in a PowerShell that was started "
                        + "with \"Run as administrator\"."
                    : "Only an administrator can change the broker service. Run the command again with sudo.");
        }
    }

    /// <param name="program">The program that runs the command.</param>
    /// <exception cref="CommandException">This process may not change the service, or there is none.</exception>
    public static void RequireInstalled(this IServiceManager service, string program)
    {
        service.RequireAdministrator(program);
        if (!service.ReadState().IsInstalled)
        {
            throw new CommandException(
                "The broker service is not installed. Install it with "
                + $"'{ServicePlatform.AdministratorCommand("service install")}'.");
        }
    }
}
