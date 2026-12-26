using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

/// <summary>What a command says after a provider or an endpoint left a profile whose settings may still name it.</summary>
internal static class SettingsNotice
{
    /// <summary>
    /// Changes nothing and never fails, because the vault is saved by then: a file that cannot be read is only mentioned.
    /// </summary>
    public static void TellAboutSettings(this OpenVault vault, string configPath, VaultProfile profile, VaultBinding removed)
    {
        if (vault.IsOfService)
        {
            return;
        }

        UserConfigFile config;
        try
        {
            config = UserConfigFile.Load(configPath);
        }
        catch (Exception exception) when (exception is CommandException or IOException or UnauthorizedAccessException)
        {
            vault.Output.WriteLine(
                $"{configPath} could not be read, so check there whether a list of models or a batch limit of {profile.Name} "
                + $"still names {removed.Name}.");
            return;
        }

        // A person can have written the file, so the name may have another spelling than the one in the vault.
        if (config.ModelOrders.Any(order => order.Profile == profile.Name
            && order.Models.Any(choice => BindingNames.Canonical(choice.Provider) == removed.Name)))
        {
            vault.Output.WriteLine(
                $"The list of models of {profile.Name} still names {removed.Name}, and tdkd skips such an entry. To change the list:"
                + $"{Environment.NewLine}  tdkd-broker profile set-models {profile.Name} <entry>...");
        }

        var limited = config.Profiles.GetValueOrDefault(profile.Name)?.Providers.Keys
            .Where(name => BindingNames.Canonical(name) == removed.Name).ToList() ?? [];
        if (limited.Count > 0)
        {
            // Like an entry of a list, limits count only for the name as the vault has it.
            var effect = limited.Contains(removed.Name)
                ? "They count again when it comes back."
                : $"tdkd ignores them, because they are written for {limited[0]}.";
            vault.Output.WriteLine(
                $"The settings of {profile.Name} still have batch limits for {removed.Name}. {effect} To "
                + $"remove them:{Environment.NewLine}  tdkd-broker rate-limit rm --profile {profile.Name} --provider {removed.Name}");
        }
    }
}
