using System.CommandLine;
using Tdkd.Broker.Platform;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class ProvisionCommand
{
    /// <summary>The whole path on Windows leaves less room in a line, and PowerShell continues one with another character.</summary>
    private static string Examples => OperatingSystem.IsWindows()
        ? $"""
              {ServicePlatform.AdministratorCommand("provision")} `
                --profile sample-dev --provider openrouter
              {ServicePlatform.AdministratorCommand("budget set")} `
                --profile sample-dev --provider openrouter --requests-per-day 200 --service
            """
        : $"""
              {ServicePlatform.AdministratorCommand("provision --profile sample-dev --provider openrouter")}
              {ServicePlatform.AdministratorCommand("budget set --profile sample-dev --provider openrouter")} \
                --requests-per-day 200 --service
            """;

    public static Command Create(Func<CommandEnvironment> environment)
    {
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that gets the key; created when there is none of that name",
            HelpName = "name",
            Required = true,
        };
        var provider = new Option<string>("--provider")
        {
            Description = "Built-in provider the key belongs to, or an endpoint the profile already declares",
            HelpName = "name",
            Required = true,
        };
        var accountId = new Option<string>("--account-id")
        {
            Description = "Account id, for a provider whose address contains one (cloudflare); asked for when missing",
            HelpName = "id",
        };

        var command = new DocumentedCommand(
            "provision",
            "Store a key for the broker service; needs administrator rights",
            $"""
            The service has a vault of its own, which this command creates at the first use. No passphrase opens it, because
            the service starts without you: the system keeps what opens it, encrypted with a key of this machine where that
            is possible. There is no recovery key either, so keep the provider keys where you got them.

            You type the key at a prompt. Then the service starts again and uses it. To change anything else, add
            {ServiceOption.OptionName} to the commands you know from your own vault.

            Built-in providers: {string.Join(", ", ProviderNames.All)}.

            {Examples}
            """)
        {
            profile,
            provider,
            accountId,
        };
        command.SetAction((parsed, _) =>
        {
            var profileName = parsed.GetRequiredValue(profile);
            if (!EntryName.IsValid(profileName))
            {
                throw new CommandException($"That is not a valid profile name. A name has {EntryName.Rule}.");
            }

            var name = BindingNames.Canonical(parsed.GetRequiredValue(provider));
            var account = parsed.GetValue(accountId);
            KeyAddCommand.CheckAccountId(name, account);
            return OpenVault.RunAsync(
                parsed, environment(), VaultChoice.NewOrServices, vault => Store(vault, profileName, name, account));
        });
        return command;
    }

    private static void Store(OpenVault vault, string profileName, string provider, string? accountId)
    {
        // Saved together with the key, so that a canceled prompt leaves no empty profile behind.
        if (vault.Payload.FindProfile(profileName) is null)
        {
            vault.Payload.Profiles.Add(new VaultProfile { Name = profileName });
        }

        KeyAddCommand.AddTyped(vault, profileName, provider, accountId);
        vault.NextStep = $"To use the profile without naming it, each user of the service runs:{Environment.NewLine}"
            + $"  tdkd-broker profile set-default {profileName}";
    }
}
