using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.Hardening.Linux;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Daemon;

/// <summary>Unlock stops with a message for the user and an exit code of its own.</summary>
internal sealed class UnlockRefusedException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <param name="Profiles">Names given with <c>--profile</c>.</param>
/// <param name="KeyVariables">Names given with <c>--key-env</c>.</param>
internal sealed record UnlockOptions(IReadOnlyList<string> Profiles, bool All, IReadOnlyList<string> KeyVariables);

/// <summary>Everything unlock takes from its surroundings. Tests replace the terminal, the vault and the clock.</summary>
internal sealed record UnlockEnvironment
{
    /// <summary>The broker wipes its keys this long after unlock, unless it is locked earlier.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(12);

    public required UserEnvironment User { get; init; }

    public required Func<IUserTerminal> OpenTerminal { get; init; }

    public required Func<TdkdPaths, IVaultStore> OpenStore { get; init; }

    public Func<X509Certificate2Collection> SystemRoots { get; init; } = SystemTrustRoots.Load;

    public Func<IReadOnlyCollection<string>> VariableNames { get; init; } = ProcessHardening.CurrentVariableNames;

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    public ForwardLimits Limits { get; init; } = ForwardLimits.Default;

    public TimeSpan Lifetime { get; init; } = DefaultLifetime;

    /// <summary>How long a broker that is being replaced gets to answer and to end.</summary>
    public TimeSpan HandoverTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// True when unlock is the whole process, as in the program: it then restricts new files to the owner, leaves the
    /// terminal once it serves, and stops on signals. A test that runs unlock inside its own process sets it to false.
    /// </summary>
    public bool OwnsProcess { get; init; }

    /// <summary>Called once the daemon serves requests.</summary>
    public Action<BrokerDaemon>? Serving { get; init; }

    public static UnlockEnvironment ForProcess() => new()
    {
        User = UserEnvironment.Current,
        OpenTerminal = UserTerminal.Open,
        OpenStore = LocalVault.Open,
        OwnsProcess = true,
    };
}

/// <summary>
/// The life of the broker a user unlocks: ask for the passphrase, open the vault, show what is about to be unlocked, load
/// the keys, take over from a broker that already runs, serve, and wipe the keys at the end.
/// </summary>
/// <remarks>
/// No passphrase and no key crosses the socket at any point. A broker that already runs is only asked what it has
/// unlocked and how much budget it used, and then told to stop; this process opens the vault itself.
/// </remarks>
internal static class UnlockFlow
{
    /// <exception cref="UnlockRefusedException">Unlock cannot go on; the message says why.</exception>
    /// <exception cref="NoTerminalException">There is no terminal to ask for the passphrase.</exception>
    /// <exception cref="VaultException">The vault cannot be opened or does not hold what was asked for.</exception>
    /// <exception cref="KeySourceException">A key of a requested profile cannot be loaded.</exception>
    /// <exception cref="UnsafeEnvironmentException">A variable is set that no option accounts for.</exception>
    public static async Task<int> RunAsync(UnlockOptions options, UnlockEnvironment environment)
    {
        ProcessHardening.CheckKeyVariables(environment.VariableNames(), options.KeyVariables);
        if (options.All && options.Profiles.Count > 0)
        {
            throw new UnlockRefusedException(ExitCodes.InvalidUsage, "Use either --profile or --all, not both");
        }

        if (OperatingSystem.IsWindows())
        {
            // The broker listens on a Unix socket; the Windows transport is a named pipe that this build does not have.
            throw new UnlockRefusedException(ExitCodes.InternalError, "This build cannot unlock on Windows yet");
        }

        var paths = TdkdPaths.For(environment.User);
        var socketPath = BrokerAddress.ForUser(environment.User).Location;
        if (environment.OwnsProcess && OperatingSystem.IsLinux())
        {
            // Before any file or socket exists, so none of them is ever open to another user.
            LinuxProcess.CreateFilesForOwnerOnly();
        }

        var (daemon, audit) = await StartAsync(options, environment, paths, socketPath);
        using (audit)
        {
            if (environment.OwnsProcess)
            {
                TerminalRelease.Detach();
            }

            environment.Serving?.Invoke(daemon);
            await daemon.RunAsync(handleSignals: environment.OwnsProcess);
        }

        return ExitCodes.Success;
    }

    [UnsupportedOSPlatform("windows")]
    private static async Task<(BrokerDaemon Daemon, FileAuditLog Audit)> StartAsync(
        UnlockOptions options, UnlockEnvironment environment, TdkdPaths paths, string socketPath)
    {
        using var terminal = environment.OpenTerminal();
        var store = environment.OpenStore(paths);
        if (!store.Exists)
        {
            throw new VaultException(VaultError.NotFound, "There is no vault yet. Run 'tdkd-broker setup' first.");
        }

        Listener previous;
        RouteTable routes;
        KeyStore keys;
        using (var session = new PassphraseIdentitySource(terminal).OpenVault(store))
        {
            if (session.CheckRollback().IsRollback)
            {
                throw new VaultException(
                    VaultError.RolledBack,
                    "The vault is older than one this machine has seen. If you restored it on purpose, run "
                    + "'tdkd-broker vault accept-rollback'.");
            }

            previous = await RunningBroker.FindAsync(socketPath, environment.HandoverTimeout);
            var (requested, carried) = ChooseProfiles(session.Payload, options, previous.Status, terminal);

            (routes, keys) = LoadKeys(session.Payload, requested, carried, options, terminal);
            if (OperatingSystem.IsLinux())
            {
                // When loading fails instead, the process ends.
                EnvironBlock.DiscardKeyVariables();
            }
        }

        UpstreamClients? clients = null;
        FileAuditLog? audit = null;
        System.Net.Sockets.Socket? socket = null;
        try
        {
            clients = CreateClients(routes, environment);
            audit = OpenAudit(paths);
            var ledger = new InMemoryBudgetLedger(environment.Clock);
            await TakeOverAsync(previous, routes, ledger, socketPath, environment, terminal);

            socket = BrokerSocket.Bind(socketPath);
            var parts = new DaemonParts(routes, keys, clients, ledger, audit, environment.Limits, environment.Clock);
            var daemon = await BrokerDaemon.StartAsync(parts, socket, socketPath, environment.Lifetime);
            terminal.WriteLine(
                $"Unlocked {routes.Profiles.Count} profile(s). The keys are wiped at "
                + $"{daemon.ExpiresAt.ToLocalTime():yyyy-MM-dd HH:mm zzz}, or earlier by 'tdkd-broker lock'.");
            return (daemon, audit);
        }
        catch (Exception exception)
        {
            keys.Dispose();
            clients?.Dispose();
            audit?.Dispose();
            socket?.Dispose();
            if (exception is BrokerSocketException or TrustRootsException)
            {
                throw new UnlockRefusedException(ExitCodes.InternalError, exception.Message);
            }

            throw;
        }
    }

    /// <summary>
    /// Returns the profiles the user asked for, and those the running broker reports that the user did not name but agrees
    /// to. A vault with a single profile needs no name.
    /// </summary>
    /// <remarks>
    /// What listens on the socket runs as the same user, and that is all that is known about it: an agent could have put it
    /// there to have more profiles unlocked than the user meant to. So its report is a question to the user, never an answer.
    /// </remarks>
    private static (IReadOnlyList<string> Requested, IReadOnlyList<string> Carried) ChooseProfiles(
        VaultPayload payload, UnlockOptions options, BrokerStatus? running, IUserTerminal terminal)
    {
        var inVault = payload.Profiles.Select(profile => profile.Name).ToList();
        List<string> requested = options.All ? inVault : [.. options.Profiles.Distinct(StringComparer.Ordinal)];
        if (requested.Except(inVault, StringComparer.Ordinal).Any())
        {
            throw new VaultException(VaultError.NotFound, "The vault has no profile of a name given with --profile");
        }

        if (requested.Count == 0 && inVault.Count == 1)
        {
            requested = inVault;
        }

        List<string> carried =
        [
            .. (running?.Profiles ?? [])
                .Select(profile => profile.Name)
                .Where(name => inVault.Contains(name, StringComparer.Ordinal) && !requested.Contains(name, StringComparer.Ordinal))
                .Distinct(StringComparer.Ordinal),
        ];
        if (carried.Count > 0 && !Confirm(
            terminal,
            $"The broker that runs now reports these other profiles as unlocked: {string.Join(", ", carried)}. "
            + "Unlock them again too? [y/N] "))
        {
            carried = [];
        }

        if (requested.Count > 0 || carried.Count > 0)
        {
            return (requested, carried);
        }

        throw inVault.Count == 0
            ? new VaultException(VaultError.NotFound, "The vault has no profile yet. Add one with 'tdkd-broker profile add'.")
            : new UnlockRefusedException(
                ExitCodes.InvalidUsage, "The vault has several profiles. Name the ones to unlock with --profile, or use --all.");
    }

    private static bool Confirm(IUserTerminal terminal, string question) =>
        terminal.ReadLine(question).Trim().ToUpperInvariant() is "Y" or "YES";

    /// <summary>
    /// Freezes the routes, shows them, and then loads the key of every binding. A profile the user named must load
    /// completely. A profile that only the running broker reported is left locked when its key is not available this time.
    /// </summary>
    private static (RouteTable Routes, KeyStore Keys) LoadKeys(
        VaultPayload payload,
        IReadOnlyList<string> requested,
        IReadOnlyList<string> carried,
        UnlockOptions options,
        IUserTerminal terminal)
    {
        var sources = new KeySourceOptions(options.KeyVariables);
        List<string> names = [.. requested, .. carried];
        var shown = false;
        while (true)
        {
            var routes = RouteTable.Freeze(payload, names);
            if (!shown)
            {
                // Before the first key is loaded, so the user sees where the keys may go while nothing holds one yet.
                Describe(routes, terminal);
                shown = true;
            }

            var keys = new KeyStore();
            string? unavailable = null;
            try
            {
                foreach (var profile in routes.Profiles)
                {
                    try
                    {
                        LoadProfile(payload.FindProfile(profile.Name)!, profile, sources, keys);
                    }
                    catch (KeySourceException) when (carried.Contains(profile.Name))
                    {
                        unavailable = profile.Name;
                        break;
                    }
                }
            }
            catch
            {
                keys.Dispose();
                throw;
            }

            if (unavailable is null)
            {
                return (routes, keys);
            }

            keys.Dispose();
            names.Remove(unavailable);
            terminal.WriteLine($"The key of profile {unavailable} is not available this time, so the profile stays locked.");
        }
    }

    private static void LoadProfile(VaultProfile stored, UnlockedRoutes profile, KeySourceOptions sources, KeyStore keys)
    {
        foreach (var binding in profile.Bindings.Where(binding => binding.KeySource is not null))
        {
            var key = KeySourceFactory.Create(binding.KeySource!.Value, sources).Resolve(stored.FindBinding(binding.Name)!);
            try
            {
                keys.Add(binding.Id, AuthHeaderText.Create(binding.Auth, key));
            }
            catch (FormatException exception)
            {
                throw new KeySourceException(
                    $"The key of {binding.Name} in profile {profile.Name} cannot be sent: {exception.Message}");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private static UpstreamClients CreateClients(RouteTable routes, UnlockEnvironment environment) =>
        new(routes, environment.SystemRoots, environment.Limits);

    private static FileAuditLog OpenAudit(TdkdPaths paths)
    {
        try
        {
            return FileAuditLog.Open(paths.StateDirectory);
        }
        catch (IOException)
        {
            throw new UnlockRefusedException(
                ExitCodes.InternalError,
                $"The audit log cannot be written in {paths.StateDirectory}, and keys are not used without one");
        }
    }

    /// <summary>
    /// Makes the socket path free. A broker hands over its budget numbers and is told to stop. Anything else that listens
    /// there is simply replaced; nothing was sent to it besides the question for its status.
    /// </summary>
    private static async Task TakeOverAsync(
        Listener previous,
        RouteTable routes,
        InMemoryBudgetLedger ledger,
        string socketPath,
        UnlockEnvironment environment,
        IUserTerminal terminal)
    {
        switch (previous.Kind)
        {
            case ListenerKind.Stranger:
                terminal.WriteLine(
                    "Something that is not tdkd-broker listens on the broker socket. It is replaced. No passphrase and no "
                    + "key was sent to it.");
                break;

            case ListenerKind.Broker:
                // Asked again right before the stop, so that requests it served while this process loaded keys count.
                var latest = await RunningBroker.FindAsync(socketPath, environment.HandoverTimeout);
                RestoreBudgets((latest.Kind == ListenerKind.Broker ? latest : previous).Status!, routes, ledger);
                var stopped = await RunningBroker.LockAsync(socketPath, environment.HandoverTimeout)
                    && await RunningBroker.WaitUntilFreeAsync(socketPath, environment.HandoverTimeout);
                if (!stopped)
                {
                    terminal.WriteLine(
                        "The broker that was running did not stop when asked. Its socket is replaced, so it can no longer "
                        + "be reached.");
                }

                break;
        }
    }

    private static void RestoreBudgets(BrokerStatus running, RouteTable routes, InMemoryBudgetLedger ledger)
    {
        var known = routes.Bindings.Select(binding => binding.Id).ToHashSet();
        foreach (var profile in running.Profiles)
        {
            foreach (var binding in profile.Bindings)
            {
                var id = new BudgetKey(profile.Name, binding.Name);
                if (known.Contains(id))
                {
                    ledger.Restore(
                        id, new BudgetUsage(binding.Budget.Day, binding.Budget.RequestsUsed, binding.Budget.InputTokensUsed));
                }
            }
        }
    }

    /// <summary>Shows the user where each key may go, so a binding that points somewhere unexpected is seen.</summary>
    private static void Describe(RouteTable routes, IUserTerminal terminal)
    {
        foreach (var profile in routes.Profiles)
        {
            terminal.WriteLine(
                profile.DefaultBinding is null ? $"Profile {profile.Name}" : $"Profile {profile.Name} (default: {profile.DefaultBinding})");
            foreach (var binding in profile.Bindings)
            {
                var source = binding.KeySource switch
                {
                    KeySourceKind.LocalVault => "key from the vault",
                    KeySourceKind.Env => "key from an environment variable",
                    KeySourceKind.Exec => "key from a helper program",
                    _ => "no key",
                };
                terminal.WriteLine($"  {binding.Name}  {binding.Origin}  {source}  {DescribeBudget(binding.Budget)}");
            }
        }
    }

    private static string DescribeBudget(BudgetLimit budget) => (budget.RequestsPerDay, budget.InputTokensPerDay) switch
    {
        (null, null) => "no daily budget",
        ({ } requests, null) => $"{requests} requests per day",
        (null, { } tokens) => $"{tokens} input tokens per day",
        ({ } requests, { } tokens) => $"{requests} requests and {tokens} input tokens per day",
    };
}
