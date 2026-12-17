using System.CommandLine;
using System.Security.Cryptography;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class KeyCompareCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var name = new Argument<string>("name")
        {
            Description = "Provider or endpoint whose key is compared",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that holds the key",
            HelpName = "name",
            Required = true,
        };

        var command = new DocumentedCommand(
            "compare",
            "Check whether a key typed at a prompt equals the stored one",
            """
            Use this after you replaced a key at its provider, to see whether the vault already has the new one. The answer
            is only whether they match; neither key is shown.

              tdkd-broker key compare openrouter --profile sample-dev
            """)
        {
            name,
            profile,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) => OpenVault.RunAsync(
            parsed, environment(), vault => Compare(vault, parsed.GetRequiredValue(profile), parsed.GetRequiredValue(name))));
        return command;
    }

    private static void Compare(OpenVault vault, string profileName, string name)
    {
        var profile = vault.RequireProfile(profileName);
        var binding = OpenVault.RequireBinding(profile, name);
        if (binding.Key is not StoredKey stored)
        {
            throw new CommandException(binding.Key is null
                ? $"{binding.Name} has no key in profile {profile.Name}."
                : $"The key of {binding.Name} is not in the vault. It comes from: {KeyText.SourceOf(binding.Key)}");
        }

        var typed = vault.Terminal.ReadSecret($"Key to compare with the one of {binding.Name} (not shown while you type): ");
        try
        {
            vault.Output.WriteLine(stored.Matches(typed) ? "The keys match." : "The keys do not match.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(typed);
        }
    }
}
