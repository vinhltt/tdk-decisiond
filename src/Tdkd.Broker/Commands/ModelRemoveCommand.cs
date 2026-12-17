using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ModelRemoveCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var models = new Argument<string[]>("model")
        {
            Description = "Model id to remove",
            Arity = ArgumentArity.OneOrMore,
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile to change",
            HelpName = "name",
            Required = true,
        };
        var provider = new Option<string>("--provider")
        {
            Description = "Provider or declared endpoint inside the profile",
            HelpName = "name",
            Required = true,
        };

        var command = new DocumentedCommand(
            "rm",
            "Remove models from the allowlist",
            """
            Removing the last model leaves an empty list, which refuses every model. To allow all of them again, use
            'tdkd-broker model allow --any'.

              tdkd-broker model rm sample-1 --profile sample-dev --provider openrouter
            """)
        {
            models,
            profile,
            provider,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) => OpenVault.RunAsync(
            parsed,
            environment(),
            vault => Remove(
                vault, parsed.GetRequiredValue(profile), parsed.GetRequiredValue(provider), parsed.GetRequiredValue(models))));
        return command;
    }

    private static void Remove(OpenVault vault, string profileName, string provider, string[] removed)
    {
        var profile = vault.RequireProfile(profileName);
        var binding = OpenVault.RequireBinding(profile, provider);
        if (binding.AllowedModels is not { } allowed)
        {
            throw new CommandException(
                $"{binding.Name} in profile {profile.Name} has no list of models, so it allows all of them. To limit it, use "
                + $"'{vault.Command("model allow")}'.");
        }

        if (removed.Except(allowed, StringComparer.Ordinal).Any())
        {
            throw new CommandException(allowed.Count == 0
                ? $"The list of {binding.Name} is empty already."
                : $"Not all of these are on the list of {binding.Name}, so nothing was changed. It has: {string.Join(", ", allowed)}");
        }

        allowed.RemoveAll(removed.Contains);
        vault.Save();
        vault.Output.WriteLine(allowed.Count == 0
            ? $"{binding.Name} in profile {profile.Name} now allows no model, so it refuses every request."
            : $"{binding.Name} in profile {profile.Name} now allows only: {string.Join(", ", allowed)}");
    }
}
