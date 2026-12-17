using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ModelAllowCommand
{
    private const int MaxModelLength = 200;

    public static Command Create(Func<CommandEnvironment> environment)
    {
        var models = new Argument<string[]>("model")
        {
            Description = "Model id to allow",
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
            "allow",
            "Allow models; once one is allowed, every other model is refused",
            """
            A provider starts without a list, and then every model is allowed. Write each id exactly as the provider does,
            in the same case.

              tdkd-broker model allow sample-1 sample-2 --profile sample-dev \
                --provider openrouter
            """)
        {
            models,
            profile,
            provider,
        };
        command.SetAction((parsed, _) =>
        {
            var added = parsed.GetRequiredValue(models);
            if (!added.All(IsModelId))
            {
                throw new CommandException(
                    $"A model id has 1 to {MaxModelLength} visible characters, without spaces or accents.");
            }

            return OpenVault.RunAsync(parsed, environment(), vault =>
            {
                var changed = vault.RequireProfile(parsed.GetRequiredValue(profile));
                var binding = OpenVault.RequireBinding(changed, parsed.GetRequiredValue(provider));
                binding.AllowedModels = [.. (binding.AllowedModels ?? []).Union(added, StringComparer.Ordinal)];
                vault.Save();
                vault.Output.WriteLine(
                    $"{binding.Name} in profile {changed.Name} now allows only: {string.Join(", ", binding.AllowedModels)}");
            });
        });
        return command;
    }

    private static bool IsModelId(string text) =>
        text.Length is > 0 and <= MaxModelLength && text.All(c => c is > ' ' and <= '~');
}
