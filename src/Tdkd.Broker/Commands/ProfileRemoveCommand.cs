using System.CommandLine;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class ProfileRemoveCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var name = new Argument<string>("name")
        {
            Description = "Profile to remove",
        };

        var command = new DocumentedCommand(
            "rm",
            "Remove a profile with its keys and endpoints",
            """
            Shows what the profile holds and asks before it removes anything.

            Its list of models and its limits for batches in your config.json are removed as well. With --service they stay,
            because every user of the service has their own.

            This only removes the keys from the vault. A key keeps working until you revoke it at its provider.
            """)
        {
            name,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) =>
        {
            var surroundings = environment();
            return OpenVault.RunAsync(
                parsed, surroundings, vault => Remove(vault, surroundings.Paths.ConfigFile, parsed.GetRequiredValue(name)));
        });
        return command;
    }

    private static void Remove(OpenVault vault, string configPath, string name)
    {
        var profile = vault.RequireProfile(name);

        // Read before anything is saved, so that a damaged file stops the command while nothing has changed.
        var config = vault.IsOfService ? null : UserConfigFile.Load(configPath);
        vault.Terminal.WriteLine(profile.Bindings.Count == 0
            ? $"Profile {name} is empty."
            : $"Profile {name} holds: {string.Join(", ", profile.Bindings.Select(binding => binding.Name))}.");
        if (profile.Bindings.Exists(binding => binding.Key is not null))
        {
            vault.Terminal.WriteParagraph(KeyText.RemovalDoesNotRevoke);
        }

        vault.Terminal.RequireConsent($"Remove profile {name}?");

        // Read again, because the settings can have changed while the question was waiting for its answer.
        config = config is null ? null : UserConfigFile.Load(configPath);
        vault.Payload.Profiles.Remove(profile);
        try
        {
            vault.Save();
        }
        finally
        {
            profile.Bindings.ForEach(binding => binding.Key?.Dispose());
        }

        vault.Output.WriteLine($"Removed profile {name}.");
        if (config is null)
        {
            vault.Output.WriteLine(
                $"A list of models and batch limits of {name} in the settings of a user stay there. Each user removes their own, "
                + $"without administrator rights:{Environment.NewLine}  tdkd-broker profile set-models {name} --none{Environment.NewLine}"
                + $"  tdkd-broker rate-limit rm --profile {name} --provider <name>");
            return;
        }

        if (config.DefaultProfile == name && vault.TryChangeSettings(
            () => config.SetDefaultProfile(null),
            $"{name} is still named as the default profile",
            "tdkd-broker profile set-default <name>"))
        {
            vault.Output.WriteLine(
                $"{name} was the default profile, and there is none now. To choose one:{Environment.NewLine}"
                + "  tdkd-broker profile set-default <name>");
        }

        // A list that stays would count again for a new profile of the same name.
        if (config.ModelOrders.Any(order => order.Profile == name) && vault.TryChangeSettings(
            () => config.RemoveModelOrder(name),
            $"The list of models of {name} is still in the settings",
            $"tdkd-broker profile set-models {name} --none"))
        {
            vault.Output.WriteLine($"Removed the list of models of {name} as well.");
        }

        // The same holds for the limits.
        if (config.Profiles.ContainsKey(name) && vault.TryChangeSettings(
            () => config.RemoveProfileSettings(name),
            $"The batch limits of {name} are still in the settings",
            $"tdkd-broker rate-limit rm --profile {name} --provider <name>"))
        {
            vault.Output.WriteLine($"Removed the batch limits of {name} as well.");
        }

        foreach (var project in config.Projects.Where(project => project.Profile == name))
        {
            vault.Output.WriteLine(
                $"{VisibleText.Of(project.Path)} still uses {name}. To change that:{Environment.NewLine}"
                + "  tdkd-broker profile bind <directory> <name>");
        }
    }
}
