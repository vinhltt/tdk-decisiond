using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class EndpointRemoveCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var name = new Argument<string>("name")
        {
            Description = "Endpoint to remove",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that holds the endpoint",
            HelpName = "name",
            Required = true,
        };

        var command = new DocumentedCommand(
            "rm",
            "Remove a declared endpoint and its key",
            """
            Removes the address, the key, the models and the limits of the endpoint from the profile.

            This only removes the key from the vault. It keeps working until you revoke it at its provider.

              tdkd-broker endpoint rm sample-gw --profile sample-dev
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
        if (binding.Endpoint is null)
        {
            throw new CommandException(
                $"{binding.Name} is a built-in provider, not an endpoint. Remove it with '{vault.Command("key rm")}'.");
        }

        using var key = binding.Key;
        if (key is not null)
        {
            vault.Terminal.WriteParagraph(KeyText.RemovalDoesNotRevoke);
        }

        vault.Terminal.RequireConsent(
            $"Remove endpoint {binding.Name} ({binding.Endpoint.Origin}) {(key is null ? "" : "and its key ")}from profile {profile.Name}?");
        var aboutDefault = vault.RemoveBinding(profile, binding);
        vault.Save();
        vault.Output.WriteLine($"Removed endpoint {binding.Name} from profile {profile.Name}.");
        if (aboutDefault is not null)
        {
            vault.Output.WriteLine(aboutDefault);
        }

        vault.TellAboutModelOrder(configPath, profile, binding);
    }
}
