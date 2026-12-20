using System.CommandLine;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

/// <summary>The vault while one user command works on it.</summary>
/// <remarks>
/// Questions go to the terminal and results to standard output, so a command also works when its output is a pipe.
/// </remarks>
/// <param name="isOfService">True for the vault of the broker service; see <see cref="ServiceOption"/>.</param>
internal sealed class OpenVault(IVaultSession session, IUserTerminal terminal, TextWriter output, bool isOfService)
{
    /// <summary>The next step after a key is in place.</summary>
    public static readonly string UnlockNext = $"Next:{Environment.NewLine}  tdkd-broker unlock";

    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(2);

    public IUserTerminal Terminal { get; } = terminal;

    public TextWriter Output { get; } = output;

    public VaultPayload Payload => session.Payload;

    /// <summary>
    /// True for the vault of the broker service. Such a command leaves the settings of every user alone, because it runs as
    /// an administrator and the service serves several users.
    /// </summary>
    public bool IsOfService { get; } = isOfService;

    /// <summary>Shown at the end when a change was saved and no broker of the user is running.</summary>
    public string? NextStep { get; set; }

    private bool IsSaved { get; set; }

    /// <summary>What failed after the vault was saved. The rest of the command happens all the same.</summary>
    private List<Exception> FailuresAfterSave { get; } = [];

    /// <summary>
    /// Opens the vault, runs <paramref name="work"/> and wipes the vault from memory again. The user's own vault takes the
    /// passphrase; with <see cref="ServiceOption"/> it is the one of the service, which then starts again to use a change.
    /// </summary>
    /// <exception cref="NoTerminalException">There is no terminal, and nothing else was looked at.</exception>
    /// <exception cref="VaultException">The vault cannot be opened, was rolled back, or changed in the meantime.</exception>
    /// <exception cref="CommandException"><paramref name="work"/> refused.</exception>
    /// <exception cref="OperationCanceledException">The user ended a prompt or did not agree.</exception>
    public static Task<int> RunAsync(ParseResult parsed, CommandEnvironment environment, Action<OpenVault> work) =>
        RunAsync(parsed, environment, ServiceOption.IsSetIn(parsed) ? VaultChoice.Services : VaultChoice.Users, work);

    /// <summary>The same for a command that decides itself which vault it works on.</summary>
    public static async Task<int> RunAsync(
        ParseResult parsed, CommandEnvironment environment, VaultChoice choice, Action<OpenVault> work)
    {
        OpenVault vault;
        using (var terminal = environment.OpenTerminal())
        using (var access = VaultAccess.Open(environment, terminal, choice))
        {
            vault = new OpenVault(
                access.Session, terminal, parsed.InvocationConfiguration.Output, isOfService: choice != VaultChoice.Users);
            work(vault);
        }

        if (vault is { IsSaved: true, IsOfService: true })
        {
            RestartService(environment.Service(), vault.Output);
            if (vault.NextStep is { } next)
            {
                vault.Output.WriteLine(next);
            }
        }
        else if (vault.IsSaved)
        {
            var listener = await RunningBroker.FindAsync(environment.Channel, StatusTimeout);
            if (listener.Kind == ListenerKind.Broker)
            {
                vault.Output.WriteLine("The running broker still uses the old settings. The change takes effect after the next:");
                vault.Output.WriteLine("  tdkd-broker unlock");
            }
            else if (vault.NextStep is { } next)
            {
                vault.Output.WriteLine(next);
            }
        }

        return vault.FailuresAfterSave switch
        {
            [] => ExitCodes.Success,
            [var failure] => throw failure,
            var several => throw new CommandException(
                string.Join(' ', several.Select(failure => $"{failure.Message.TrimEnd('.')}.")), ExitCodes.InternalError),
        };
    }

    /// <exception cref="CommandException">The service does not serve; the change is saved all the same.</exception>
    public static void RestartService(IServiceManager service, TextWriter output)
    {
        service.Restart();
        output.WriteLine("The broker service was started again and uses the new settings.");
    }

    /// <summary>A follow-up command for the same vault, as it is typed in a terminal.</summary>
    public string Command(string command) => IsOfService
        ? ServicePlatform.AdministratorCommand($"{command} {ServiceOption.OptionName}")
        : $"tdkd-broker {command}";

    /// <param name="acceptOlder">Only the command that accepts a rollback goes on with an older vault.</param>
    public static IVaultSession Unlock(CommandEnvironment environment, IUserTerminal terminal, bool acceptOlder = false)
    {
        var session = new PassphraseIdentitySource(terminal).OpenVault(FindStore(environment));
        return acceptOlder ? session : RefuseRollback(session, "tdkd-broker vault accept-rollback");
    }

    /// <exception cref="VaultException">There is no vault.</exception>
    public static IVaultStore FindStore(CommandEnvironment environment)
    {
        var store = environment.OpenStore();
        return store.Exists
            ? store
            : throw new VaultException(VaultError.NotFound, "There is no vault yet. Create one with 'tdkd-broker setup'.");
    }

    /// <summary>Returns the session, or disposes it when the vault is older than one this machine has seen.</summary>
    /// <param name="acceptCommand">The command that accepts the older vault.</param>
    public static IVaultSession RefuseRollback(IVaultSession session, string acceptCommand)
    {
        try
        {
            return !session.CheckRollback().IsRollback
                ? session
                : throw new VaultException(
                    VaultError.RolledBack,
                    "The vault is older than one this machine has seen, so nothing was changed. If you restored it on "
                    + $"purpose, run '{acceptCommand}'.");
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Saves the vault. When only a step after that fails, the rest of the command still has to happen, because the change is
    /// in force; the failure is reported at the end.
    /// </summary>
    /// <exception cref="VaultException">Another process changed the vault; nothing was saved.</exception>
    /// <exception cref="IOException">The vault could not be written; nothing was saved.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public void Save()
    {
        try
        {
            session.Save(session.Payload);
        }
        catch (VaultException exception) when (exception.Error == VaultError.ChangedWithFailure)
        {
            FailuresAfterSave.Add(exception);
        }

        IsSaved = true;
    }

    /// <summary>
    /// Changes the default profile after the vault was saved. When that fails, running the command again is no way out, because
    /// its change of the vault is in force. So the failure is reported at the end, with the command that does the rest.
    /// </summary>
    /// <param name="profile">Null leaves no default.</param>
    /// <param name="consequence">What the user has to know when the file stays as it is.</param>
    /// <param name="remedy">The command that does the rest.</param>
    /// <returns>False when the file could not be written.</returns>
    public bool TrySetDefaultProfile(UserConfigFile config, string? profile, string consequence, string remedy)
    {
        try
        {
            config.SetDefaultProfile(profile);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FailuresAfterSave.Add(new CommandException(
                $"The vault is saved, so do not run this command again. {consequence}, because the settings could not be written: "
                + $"{exception.Message.TrimEnd('.')}. Check the permissions of that path and the free space on its disk, then run "
                + $"'{remedy}'.",
                ExitCodes.InternalError));
            return false;
        }
    }

    /// <exception cref="CommandException">The vault has no such profile.</exception>
    public VaultProfile RequireProfile(string name) => Payload.FindProfile(name) ?? throw new CommandException(
        $"The vault has no profile of that name. {ListOf("It has", Payload.Profiles.Select(profile => profile.Name))} "
        + $"Create one with '{Command("profile add <name>")}'.");

    /// <summary>The named profile, or all of them when no name was given.</summary>
    public IReadOnlyList<VaultProfile> SelectProfiles(string? name) => name is null ? Payload.Profiles : [RequireProfile(name)];

    /// <param name="name">A provider name in any case, or the exact name of a declared endpoint.</param>
    /// <exception cref="CommandException">The profile has no such provider or endpoint.</exception>
    public static VaultBinding RequireBinding(VaultProfile profile, string name) =>
        profile.FindBinding(BindingNames.Canonical(name)) ?? throw new CommandException(
            $"Profile {profile.Name} has no provider or endpoint of that name. "
            + ListOf("It has", profile.Bindings.Select(binding => binding.Name)));

    private static string ListOf(string start, IEnumerable<string> names)
    {
        var all = string.Join(", ", names);
        return all.Length == 0 ? $"{start} none yet." : $"{start}: {all}.";
    }
}

/// <summary>Names and defaults of the providers and endpoints in a profile.</summary>
internal static class BindingNames
{
    /// <summary>Returns the built-in spelling of a provider name, and any other name unchanged.</summary>
    public static string Canonical(string name) =>
        ProviderNames.All.FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;

    /// <summary>Adds a binding. The first one of a profile becomes its default.</summary>
    /// <returns>What to tell the user about the default, or null.</returns>
    public static string? AddBinding(this OpenVault vault, VaultProfile profile, VaultBinding binding)
    {
        var isFirst = profile.Bindings.Count == 0;
        profile.Bindings.Add(binding);
        if (!isFirst)
        {
            return null;
        }

        profile.DefaultBinding = binding.Name;
        return $"{binding.Name} is now the default provider of {profile.Name}, because it is the first one. To change that:"
            + $"{Environment.NewLine}  {vault.Command($"profile set-provider {profile.Name} <name>")}";
    }

    /// <summary>Removes a binding, and the default when that was it. The caller disposes the key.</summary>
    /// <returns>What to tell the user about the default, or null.</returns>
    public static string? RemoveBinding(this OpenVault vault, VaultProfile profile, VaultBinding binding)
    {
        profile.Bindings.Remove(binding);
        if (profile.DefaultBinding != binding.Name)
        {
            return null;
        }

        profile.DefaultBinding = null;
        return profile.Bindings.Count == 0
            ? $"{binding.Name} was the default provider of {profile.Name}. The next one you add becomes the default."
            : $"{binding.Name} was the default provider of {profile.Name}, which has none now. To choose one:"
                + $"{Environment.NewLine}  {vault.Command($"profile set-provider {profile.Name} <name>")}";
    }
}
