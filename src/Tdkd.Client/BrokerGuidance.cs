using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client;

/// <summary>
/// What an agent should do when only the user can help and a broker answered. A broker of the user takes over a change when it
/// is unlocked again. The service has no unlock: it opens every profile in its own vault, which only an administrator changes,
/// and starts again by itself after a change.
/// </summary>
/// <param name="Level">Known from the listener, not from what the broker says.</param>
internal sealed record BrokerGuidance(ProtectionLevel Level, OsFamily Os)
{
    private bool IsService => Level == ProtectionLevel.L2;

    /// <summary>The state of a profile that this broker does not offer, and what to do about it.</summary>
    public string MissingProfile(string profile) =>
        $"{(IsService ? "not in the vault of the broker service" : "not unlocked")}. {OfferProfile(profile)}";

    public string OfferProfile(string profile) => IsService
        ? $"Ask the user to check the name, or to add the profile with {Provision(profile)}"
        : $"Ask the user to run 'tdkd-broker unlock --profile {SafeText.OneLine(profile)}' in their own terminal";

    /// <summary>For a profile without any provider.</summary>
    public string AddKey(string profile) => IsService
        ? $"ask the user to add a key with {Provision(profile)}"
        : "ask the user to add a key with 'tdkd-broker key add' and to unlock again";

    public string StopOnBudget(string profile, string binding)
    {
        const string NewLimit = "with a new --requests-per-day or --input-tokens-per-day";
        var command = $"budget set --profile {SafeText.OneLine(profile)} --provider {SafeText.OneLine(binding)}";
        return "Stop sending requests and tell the user; only the user can raise the limit, by running "
            + (IsService
                ? $"{ForAdministrator($"{command} --service")}, {NewLimit}"
                : $"'tdkd-broker {command}' in their own terminal, {NewLimit}, and then 'tdkd-broker unlock'");
    }

    public string InstallSameVersion() => "Ask the user to install tdkd and tdkd-broker in the same version"
        + (IsService ? $" with {ForAdministrator("update")}" : " and to run 'tdkd-broker unlock' again in their own terminal");

    public string Update() => "ask the user to run "
        + (IsService ? ForAdministrator("update") : "'tdkd-broker update' in their own terminal");

    private string Provision(string profile) =>
        ForAdministrator($"provision --profile {SafeText.OneLine(profile)} --provider <provider>");

    private string ForAdministrator(string command) =>
        $"'{ServicePaths.AdministratorCommandFor(Os, command)}' in {Guidance.AdministratorTerminal(Os)}";
}
