using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ProfileSetProviderCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var profile = new Argument<string>("profile")
        {
            Description = "Profile to change",
        };
        var provider = new Argument<string>("provider")
        {
            Description = "Provider or declared endpoint of that profile",
        };

        var command = new DocumentedCommand(
            "set-provider",
            "Choose the provider that a profile uses when a request names none",
            """
            The provider must already have a key in the profile, or be one of its declared endpoints. The first one you
            add becomes the default by itself.

              tdkd-broker profile set-provider sample-dev openrouter
            """)
        {
            profile,
            provider,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) => OpenVault.RunAsync(parsed, environment(), vault =>
        {
            var changed = vault.RequireProfile(parsed.GetRequiredValue(profile));
            var binding = OpenVault.RequireBinding(changed, parsed.GetRequiredValue(provider));
            changed.DefaultBinding = binding.Name;
            vault.Save();
            vault.Output.WriteLine($"{binding.Name} is now the default provider of {changed.Name}.");
        }));
        return command;
    }
}
