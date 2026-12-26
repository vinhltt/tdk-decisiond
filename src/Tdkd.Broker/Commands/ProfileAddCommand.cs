using System.CommandLine;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class ProfileAddCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var name = new Argument<string>("name")
        {
            Description = "Name of the new profile",
        };

        var command = new DocumentedCommand(
            "add",
            "Create an empty profile",
            $"""
            A profile is a named set of providers with their keys, models and limits, for example one for each customer or
            project. Agents choose a profile by name and can use only the profiles you unlocked.

            A name has {EntryName.Rule}.

            Your first profile becomes the default, which tdkd uses when nothing else names one. Next, give it a key:
              tdkd-broker key add --profile sample-dev --provider openrouter
            """)
        {
            name,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) =>
        {
            var newName = parsed.GetRequiredValue(name);
            if (!EntryName.IsValid(newName))
            {
                throw new CommandException($"That is not a valid profile name. A name has {EntryName.Rule}.");
            }

            var surroundings = environment();
            return OpenVault.RunAsync(
                parsed,
                surroundings,
                ServiceOption.IsSetIn(parsed) ? VaultChoice.NewOrServices : VaultChoice.Users,
                vault => Add(vault, surroundings.Paths.ConfigFile, newName));
        });
        return command;
    }

    private static void Add(OpenVault vault, string configPath, string name)
    {
        if (vault.Payload.FindProfile(name) is not null)
        {
            throw new CommandException($"There is already a profile {name}.");
        }

        // Read before anything is saved, so that a damaged file stops the command while nothing has changed.
        var config = vault.Payload.Profiles.Count == 0 && !vault.IsOfService ? UserConfigFile.Load(configPath) : null;
        vault.Payload.Profiles.Add(new VaultProfile { Name = name });
        vault.Save();
        vault.Output.WriteLine($"Added profile {name}.");
        vault.NextStep = $"Next:{Environment.NewLine}  {vault.Command($"key add --profile {name} --provider <provider>")}"
            + $"{Environment.NewLine}Providers: {string.Join(", ", ProviderNames.All)}";

        if (config is { DefaultProfile: null })
        {
            if (vault.TryChangeSettings(
                () => config.SetDefaultProfile(name),
                $"{name} is not the default profile yet", $"tdkd-broker profile set-default {name}"))
            {
                vault.Output.WriteLine(
                    $"{name} is now the default profile, because it is the first one. To change that:{Environment.NewLine}"
                    + "  tdkd-broker profile set-default <name>");
            }
        }
        else if (config is not null && config.DefaultProfile != name)
        {
            vault.Output.WriteLine(
                $"The default profile in {configPath} is another one, which the vault does not have. To change that:"
                + $"{Environment.NewLine}  tdkd-broker profile set-default {name}");
        }
    }
}
