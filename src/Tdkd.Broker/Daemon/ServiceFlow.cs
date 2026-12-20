using System.Security.Cryptography.X509Certificates;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Daemon;

/// <summary>Everything the service takes from its surroundings. Tests replace the system, the vault and the clock.</summary>
internal sealed record ServiceEnvironment
{
    public required IServiceRuntime Runtime { get; init; }

    public required Func<IVaultStore> OpenStore { get; init; }

    public Func<X509Certificate2Collection> SystemRoots { get; init; } = SystemTrustRoots.Load;

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    public ForwardLimits Limits { get; init; } = ForwardLimits.Default;

    /// <summary>As for <see cref="UnlockEnvironment.OwnsProcess"/>.</summary>
    public bool OwnsProcess { get; init; }

    /// <summary>Called once the daemon serves requests.</summary>
    public Action<BrokerDaemon>? Serving { get; init; }

    public static ServiceEnvironment ForProcess()
    {
        var runtime = ServicePlatform.Runtime();
        return new ServiceEnvironment
        {
            Runtime = runtime,
            OpenStore = () => LocalVault.ForService(runtime.Paths),
            OwnsProcess = true,
        };
    }
}

/// <summary>
/// The life of the broker service: open the vault with the identity that the system unwrapped, load the keys of every
/// profile, serve until the system stops the service, and wipe the keys.
/// </summary>
/// <remarks>
/// Nobody sits at a terminal, so everything that would be a question during unlock is a refusal here. The message goes to
/// standard error, which systemd records, or into the event log of Windows.
/// </remarks>
internal static class ServiceFlow
{
    /// <exception cref="CommandException">The process is not the service, or a part of its installation is missing.</exception>
    /// <exception cref="VaultException">The vault cannot be opened, or is older than one this machine has seen.</exception>
    /// <exception cref="KeySourceException">The vault holds a key that does not come from the vault itself.</exception>
    /// <exception cref="BudgetLedgerException">The used budget cannot be read or stored.</exception>
    public static async Task<int> RunAsync(ServiceEnvironment environment)
    {
        environment.Runtime.RequireServiceProcess();
        if (environment.OwnsProcess && !OperatingSystem.IsWindows())
        {
            UnixProcess.CreateFilesForOwnerOnly();
        }

        var (daemon, audit) = await StartAsync(environment);
        using (audit)
        {
            environment.Runtime.ReportServing(() => daemon.RequestStop(BrokerDaemon.StoppedBySignal));
            environment.Serving?.Invoke(daemon);
            await daemon.RunAsync(handleSignals: environment.OwnsProcess);
        }

        return ExitCodes.Success;
    }

    private static async Task<(BrokerDaemon Daemon, FileAuditLog Audit)> StartAsync(ServiceEnvironment environment)
    {
        var (routes, keys) = LoadKeys(environment);
        UpstreamClients? clients = null;
        FileAuditLog? audit = null;
        IBrokerListener? listener = null;
        try
        {
            clients = new UpstreamClients(routes, environment.SystemRoots, environment.Limits);
            audit = OpenAudit(environment.Runtime.Paths.DataDirectory);
            var ledger = FileBudgetLedger.Open(environment.Runtime.Paths.DataDirectory, environment.Clock);
            listener = environment.Runtime.Listen();
            var parts = new DaemonParts(routes, keys, clients, ledger, audit, environment.Limits, environment.Clock);
            return (await BrokerDaemon.StartAsync(parts, listener, DaemonPolicy.ForService), audit);
        }
        catch (Exception exception)
        {
            keys.Dispose();
            clients?.Dispose();
            audit?.Dispose();
            listener?.Dispose();
            if (exception is BrokerChannelException or TrustRootsException)
            {
                throw new CommandException(exception.Message, ExitCodes.InternalError);
            }

            throw;
        }
    }

    private static (RouteTable Routes, KeyStore Keys) LoadKeys(ServiceEnvironment environment)
    {
        var store = environment.OpenStore();
        if (!store.Exists)
        {
            throw new VaultException(
                VaultError.NotFound,
                "The service has no vault yet. Store a key with "
                + $"'{ServicePlatform.AdministratorCommand("provision --profile <name> --provider <provider>")}'.");
        }

        using var session = environment.Runtime.Identity.OpenVault(store);
        if (session.CheckRollback().IsRollback)
        {
            throw new VaultException(
                VaultError.RolledBack,
                "The vault is older than one this machine has seen. If you restored it on purpose, run "
                + $"'{ServicePlatform.AdministratorCommand("vault accept-rollback --service")}'.");
        }

        RequireOwnKeys(session.Payload);
        var routes = RouteTable.Freeze(session.Payload, [.. session.Payload.Profiles.Select(profile => profile.Name)]);
        return (routes, ProfileKeys.Load(session.Payload, routes, new KeySourceOptions([])));
    }

    /// <summary>
    /// The commands never store anything else, but this process must not start a program or read a variable even if the
    /// vault asks for it.
    /// </summary>
    private static void RequireOwnKeys(VaultPayload payload)
    {
        foreach (var profile in payload.Profiles)
        {
            if (profile.Bindings.Find(binding => binding.Key is not (null or StoredKey)) is { } other)
            {
                throw new KeySourceException(
                    $"The key of {other.Name} in profile {profile.Name} is not in the vault, and the service takes keys from "
                    + "nowhere else");
            }
        }
    }

    private static FileAuditLog OpenAudit(string directory)
    {
        try
        {
            return FileAuditLog.Open(directory);
        }
        catch (IOException)
        {
            throw new CommandException(
                $"The audit log cannot be written in {directory}, and keys are not used without one", ExitCodes.InternalError);
        }
    }
}
