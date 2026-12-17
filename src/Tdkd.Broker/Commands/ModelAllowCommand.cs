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
            Arity = ArgumentArity.ZeroOrMore,
        };
        var any = new Option<bool>("--any")
        {
            Description = "Drop the list, so that every model is allowed again",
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
              tdkd-broker model allow --any --profile sample-dev --provider openrouter
            """)
        {
            models,
            any,
            profile,
            provider,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) =>
        {
            var added = parsed.GetValue(models) ?? [];
            var allowsAny = parsed.GetValue(any);
            if (allowsAny == added.Length > 0)
            {
                throw new CommandException("Name the models to allow, or use --any to allow all of them, but not both.");
            }

            if (!added.All(IsModelId))
            {
                throw new CommandException(
                    $"A model id has 1 to {MaxModelLength} visible characters, without spaces or accents.");
            }

            return OpenVault.RunAsync(parsed, environment(), vault =>
            {
                var changed = vault.RequireProfile(parsed.GetRequiredValue(profile));
                var binding = OpenVault.RequireBinding(changed, parsed.GetRequiredValue(provider));
                binding.AllowedModels = allowsAny
                    ? null
                    : [.. (binding.AllowedModels ?? []).Union(added, StringComparer.Ordinal)];
                vault.Save();
                vault.Output.WriteLine(binding.AllowedModels is null
                    ? $"{binding.Name} in profile {changed.Name} now allows every model."
                    : $"{binding.Name} in profile {changed.Name} now allows only: {string.Join(", ", binding.AllowedModels)}");
            });
        });
        return command;
    }

    private static bool IsModelId(string text) =>
        text.Length is > 0 and <= MaxModelLength && text.All(c => c is > ' ' and <= '~');
}
