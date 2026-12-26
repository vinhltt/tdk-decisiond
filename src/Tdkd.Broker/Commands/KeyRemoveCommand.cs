using System.CommandLine;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class KeyRemoveCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var name = new Argument<string>("name")
        {
            Description = "Provider or endpoint whose key is removed",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that holds the key",
            HelpName = "name",
            Required = true,
        };

        var command = new DocumentedCommand(
            "rm",
            "Remove a key from a profile",
            """
            For a built-in provider, the provider leaves the profile together with its models and limits. An endpoint stays
            declared and is then called without a key; to remove it too, use 'tdkd-broker endpoint rm'.

            This only removes the key from the vault. It keeps working until you revoke it at its provider.

              tdkd-broker key rm openrouter --profile sample-dev
            """)
        {
            name,
            profile,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) =>
        {
            var surroundings = environment();
            return OpenVault.RunAsync(parsed, surroundings, vault => Remove(
                vault, surroundings.Paths.ConfigFile, parsed.GetRequiredValue(profile), parsed.GetRequiredValue(name)));
        });
        return command;
    }

    private static void Remove(OpenVault vault, string configPath, string profileName, string name)
    {
        var profile = vault.RequireProfile(profileName);
        var binding = OpenVault.RequireBinding(profile, name);
        using var key = binding.Key ?? throw new CommandException($"{binding.Name} has no key in profile {profile.Name}.");

        vault.Terminal.WriteParagraph(KeyText.RemovalDoesNotRevoke);
        vault.Terminal.RequireConsent($"Remove the key of {binding.Name} ({KeyText.Describe(key)}) from profile {profile.Name}?");

        string? aboutDefault = null;
        binding.Key = null;
        if (binding.Endpoint is null)
        {
            aboutDefault = vault.RemoveBinding(profile, binding);
        }

        vault.Save();
        vault.Output.WriteLine($"Removed the key of {binding.Name} from profile {profile.Name}.");
        if (binding.Endpoint is not null)
        {
            vault.Output.WriteLine($"{binding.Name} stays declared and is called without a key.");
        }

        if (aboutDefault is not null)
        {
            vault.Output.WriteLine(aboutDefault);
        }

        if (binding.Endpoint is null)
        {
            vault.TellAboutModelOrder(configPath, profile, binding);
        }
    }
}
