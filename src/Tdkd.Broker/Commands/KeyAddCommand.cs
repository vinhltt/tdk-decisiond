using System.CommandLine;
using System.Security.Cryptography;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class KeyAddCommand
{
    /// <summary>
    /// Only Linux can start exactly the file that the broker checked. On macOS another program of the user could replace the
    /// helper between the check and the start, and on Windows it could read what the helper hands over.
    /// </summary>
    private static readonly bool HasHelpers = OperatingSystem.IsLinux();

    /// <summary>Makes the key once the vault is open, with whatever it still has to ask the user.</summary>
    private delegate VaultKey KeyMaker(IUserTerminal terminal, string provider);

    public static Command Create(Func<CommandEnvironment> environment)
    {
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that gets the key",
            HelpName = "name",
            Required = true,
        };
        var provider = new Option<string>("--provider")
        {
            Description = "Built-in provider the key belongs to, or an endpoint the profile already declares",
            HelpName = "name",
            Required = true,
        };
        var source = new Option<string>("--source")
        {
            Description = "Where the key comes from at unlock",
            HelpName = HasHelpers ? null : $"{KeyText.LocalVaultSource}|{KeyText.EnvironmentSource}",
            Hidden = OperatingSystem.IsWindows(),
            DefaultValueFactory = _ => KeyText.LocalVaultSource,
        };
        source.AcceptOnlyFromAmong(KeyText.LocalVaultSource, KeyText.EnvironmentSource, KeyText.HelperSource);
        var keyVariable = new Option<string>("--key-env")
        {
            Description = "With --source env: the environment variable that holds the key at unlock",
            HelpName = "variable",
            Hidden = OperatingSystem.IsWindows(),
        };
        var passedVariables = new Option<string[]>("--pass-env")
        {
            Description = "With --source exec: environment variable the helper may see; repeat for several",
            HelpName = "variable",
            Hidden = !HasHelpers,
        };
        var accountId = new Option<string>("--account-id")
        {
            Description = "Account id, for a provider whose address contains one (cloudflare); asked for when missing",
            HelpName = "id",
        };
        var helper = new Argument<string[]>("helper")
        {
            Description = "With --source exec: absolute path of the helper and its arguments, after --",
            Arity = ArgumentArity.ZeroOrMore,
            Hidden = !HasHelpers,
        };

        var command = new DocumentedCommand(
            "add",
            "Bind a key to a provider; the key is typed at a prompt, never passed as an argument",
            OperatingSystem.IsWindows() ? DetailsForWindows : Details)
        {
            profile,
            provider,
            source,
            keyVariable,
            passedVariables,
            accountId,
            helper,
            new ServiceOption(),
        };
        command.Validators.Add(result =>
        {
            // Tokens, not values: reading the value of an option that failed its own check throws.
            var usesHelper = result.GetResult(source)?.Tokens is [{ Value: KeyText.HelperSource }];
            if (!usesHelper && result.GetResult(helper)?.Tokens.Count > 0)
            {
                result.AddError(
                    OperatingSystem.IsWindows()
                        ? "This command takes no further arguments. A key is never accepted as an argument."
                        : "Extra arguments are the helper of --source exec. A key is never accepted as an argument.");
            }
        });
        command.SetAction((parsed, _) =>
        {
            if (ServiceOption.IsSetIn(parsed) && parsed.GetRequiredValue(source) != KeyText.LocalVaultSource)
            {
                throw new CommandException(
                    $"The broker service takes keys only from its own vault, so {ServiceOption.OptionName} goes with --source "
                    + $"{KeyText.LocalVaultSource} alone.");
            }

            var makeKey = PrepareKey(
                parsed.GetRequiredValue(source),
                parsed.GetValue(keyVariable),
                parsed.GetValue(passedVariables) ?? [],
                parsed.GetValue(helper) ?? []);
            var name = BindingNames.Canonical(parsed.GetRequiredValue(provider));
            var account = parsed.GetValue(accountId);
            CheckAccountId(name, account);
            return OpenVault.RunAsync(
                parsed, environment(), vault => Add(vault, parsed.GetRequiredValue(profile), name, account, makeKey));
        });
        return command;
    }

    private static string Details =>
        $"""
        Built-in providers: {string.Join(", ", ProviderNames.All)}.
        For any other address, use 'tdkd-broker endpoint add'.

        Sources:
          local-vault  You paste the key now, and the encrypted vault keeps it.
          env          The vault keeps only the name of a variable, which has to be in
                       capital letters. Set it when you unlock, and name it there:
                       tdkd-broker unlock --key-env SAMPLE_KEY{(HasHelpers ? AboutHelpers : "")}

        If the provider already has a key in this profile, you are asked before it is replaced. Its models and
        limits stay.

          tdkd-broker key add --profile sample-dev --provider openrouter
          tdkd-broker key add --profile sample-dev --provider openai \
            --source env --key-env SAMPLE_KEY{(HasHelpers ? HelperExample : "")}
        """;

    private const string AboutHelpers = """

          exec         The vault keeps the path, checksum and arguments of a
                       program. Every unlock runs it and takes the key from its
                       output. You see all of it and confirm it here. It gets
                       only the variables you name with --pass-env.
        """;

    private const string HelperExample = """

          tdkd-broker key add --profile sample-dev --provider gemini \
            --source exec --pass-env HOME -- /usr/local/bin/sample-vault read gemini
        """;

    /// <summary>The same without the sources that Windows does not have; see <see cref="PrepareKey"/>.</summary>
    private static string DetailsForWindows =>
        $"""
        Built-in providers: {string.Join(", ", ProviderNames.All)}.
        For any other address, use 'tdkd-broker endpoint add'.

        You paste the key at the prompt, and the encrypted vault keeps it.

        If the provider already has a key in this profile, you are asked before it is replaced. Its models and
        limits stay.

          tdkd-broker key add --profile sample-dev --provider openrouter
        """;

    /// <summary>Checks everything that can be checked before the user types a passphrase.</summary>
    private static KeyMaker PrepareKey(
        string source, string? keyVariable, string[] passedVariables, string[] helper)
    {
        if (OperatingSystem.IsWindows()
            && (source != KeyText.LocalVaultSource || keyVariable is not null || passedVariables.Length > 0))
        {
            throw new CommandException(
                "On Windows, the broker takes keys only from its encrypted vault, because every program of this user can read "
                + "what a variable or a helper program hands over. Leave out the options for them, and paste the key at the "
                + "prompt.");
        }

        if (OperatingSystem.IsMacOS() && (source == KeyText.HelperSource || passedVariables.Length + helper.Length > 0))
        {
            throw new CommandException(
                "On macOS, the broker runs no helper program for a key, because another program of this user could replace the "
                + "helper between the check and the start. Use --source env, or paste the key at the prompt.");
        }

        // Before anything else is wrong with the options, so that whoever pasted a key hears what to do about it.
        if (keyVariable is not null)
        {
            CheckVariable("--key-env", keyVariable);
        }

        Array.ForEach(passedVariables, variable => CheckVariable("--pass-env", variable));
        if (source != KeyText.EnvironmentSource && keyVariable is not null)
        {
            throw new CommandException("--key-env is only for --source env.");
        }

        if (source != KeyText.HelperSource && passedVariables.Length > 0)
        {
            throw new CommandException("--pass-env is only for --source exec.");
        }

        switch (source)
        {
            case KeyText.EnvironmentSource:
                if (keyVariable is null)
                {
                    throw new CommandException("--source env needs --key-env with the name of the variable.");
                }

                if (EnvironmentPolicy.AllowedNames.Contains(keyVariable, StringComparer.Ordinal))
                {
                    throw new CommandException(
                        $"--key-env cannot name {keyVariable}: the broker reads that variable itself, so it would stay visible "
                        + "to your other processes. Use a variable of its own for the key.",
                        ExitCodes.UnsafeEnvironment);
                }

                return (_, _) => new EnvironmentKey(keyVariable);

            case KeyText.HelperSource:
                var program = HelperProgram.Inspect(helper, passedVariables);
                return (terminal, name) =>
                {
                    HelperProgram.RequireConsent(program, name, terminal);
                    return program;
                };

            default:
                return AskForKey;
        }
    }

    private static StoredKey AskForKey(IUserTerminal terminal, string provider)
    {
        var typed = terminal.ReadKey($"Key for {provider} (not shown while you type): ")!;
        try
        {
            return StoredKeys.Create(typed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(typed);
        }
    }

    /// <summary>
    /// Many keys have only letters and digits, so they could be the name of a variable. Hardly any of them has only capital
    /// letters, and hardly any variable has others. The vault keeps the name, and several commands show it.
    /// </summary>
    private static void CheckVariable(string option, string name)
    {
        if (EnvironmentPolicy.IsName(name) && EnvironmentPolicy.IsRefusedKeyVariable(name))
        {
            throw new CommandException(
                $"{option} names a variable that is refused: it changes how programs load code or where their traffic goes.",
                ExitCodes.UnsafeEnvironment);
        }

        if (!VariableName.MayBeShown(name))
        {
            throw new CommandException(
                $"{option} needs the name of a variable: capital letters, digits and underscores, not starting with a digit, "
                + "such as SAMPLE_KEY. What was given is not repeated here, because it may be a key. If it is one, remove it "
                + "from the history of your shell, and replace it at its provider.");
        }
    }

    private static bool NeedsAccountId(string provider) =>
        BuiltInRoutes.Find(provider)?.Routes.Any(route => route.NeedsAccountId) ?? false;

    /// <summary>Asks for a key at the terminal and stores it, as the command does without further options.</summary>
    public static void AddTyped(OpenVault vault, string profileName, string provider, string? accountId) =>
        Add(vault, profileName, provider, accountId, AskForKey);

    /// <exception cref="CommandException">The provider takes no account id, or this is not one.</exception>
    public static void CheckAccountId(string provider, string? accountId)
    {
        if (accountId is null)
        {
            return;
        }

        if (!NeedsAccountId(provider))
        {
            throw new CommandException("--account-id is only for a provider whose address contains one, such as cloudflare.");
        }

        if (!RouteTemplate.IsValidAccountId(accountId))
        {
            throw new CommandException($"--account-id is not valid. {AccountIdRule}");
        }
    }

    private const string AccountIdRule = "An account id has 1 to 64 letters, digits, dashes or underscores.";

    private static void Add(OpenVault vault, string profileName, string provider, string? accountId, KeyMaker makeKey)
    {
        var profile = vault.RequireProfile(profileName);
        var binding = profile.FindBinding(provider);
        if (binding is null && !ProviderNames.IsBuiltIn(provider))
        {
            throw new CommandException(
                $"Profile {profile.Name} has no endpoint of that name, and there is no such built-in provider. The built-in "
                + $"ones are {string.Join(", ", ProviderNames.All)}. To use another address, run '{vault.Command("endpoint add")}'.");
        }

        if (binding?.Key is { } present)
        {
            vault.Terminal.RequireConsent(
                $"{provider} already has a key in profile {profile.Name} ({KeyText.Describe(present)}). Replace it?");
        }

        if (binding?.Endpoint is { } endpoint)
        {
            vault.Terminal.RequireConsentToSendKey(endpoint.Origin);
        }

        if (NeedsAccountId(provider))
        {
            accountId ??= binding?.AccountId ?? AskForAccountId(vault.Terminal, provider);
        }

        var key = makeKey(vault.Terminal, provider);
        using var replaced = binding?.Key;
        string? aboutDefault = null;
        if (binding is null)
        {
            binding = new VaultBinding { Name = provider };
            aboutDefault = vault.AddBinding(profile, binding);
        }

        // From here on the open vault owns the new key and wipes it.
        binding.Key = key;
        binding.AccountId = accountId;
        vault.Save();

        vault.Output.WriteLine(Describe(key, provider, profile.Name));
        if (aboutDefault is not null)
        {
            vault.Output.WriteLine(aboutDefault);
        }

        vault.NextStep = vault.IsOfService ? null : VariablesToSet(key) is { Count: > 0 } variables
            ? $"Next, set {string.Join(" and ", variables)} and run:{Environment.NewLine}  tdkd-broker unlock "
                + string.Join(' ', variables.Select(variable => $"--key-env {variable}"))
            : OpenVault.UnlockNext;
    }

    /// <summary>The variables that reach the broker only when the user names them at unlock.</summary>
    private static IReadOnlyList<string> VariablesToSet(VaultKey key) => key switch
    {
        EnvironmentKey variable => [variable.Variable],
        HelperKey helper => [.. helper.PassedVariables.Except(EnvironmentPolicy.AllowedNames, StringComparer.Ordinal)],
        _ => [],
    };

    private static string AskForAccountId(IUserTerminal terminal, string provider)
    {
        while (true)
        {
            var typed = terminal.ReadLine($"Account id for {provider} (not a secret; its dashboard shows it): ").Trim();
            if (RouteTemplate.IsValidAccountId(typed))
            {
                return typed;
            }

            terminal.WriteLine($"{AccountIdRule} Try again, or press Ctrl-C to stop.");
        }
    }

    private static string Describe(VaultKey key, string provider, string profile) => key switch
    {
        EnvironmentKey variable => $"{provider} in profile {profile} now takes its key from the variable {variable.Variable}.",
        HelperKey helper => $"{provider} in profile {profile} now gets its key from {VisibleText.Of(helper.FileName)}.",
        _ => $"Saved the key of {provider} in profile {profile}: {KeyText.Describe(key)}",
    };
}
