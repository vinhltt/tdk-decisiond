namespace Tdkd.Client;

/// <summary>
/// What an agent should do when only the user can help. The wording names the user and their own terminal, because an agent
/// must never run a <c>tdkd-broker</c> command itself.
/// </summary>
internal static class Guidance
{
    public const string Unlock = "Ask the user to run 'tdkd-broker unlock' in their own terminal";

    public const string StopOnBudget =
        "Stop sending requests and tell the user; only the user can raise the limit with 'tdkd-broker budget set'";

    public static string UnlockProfile(string profile) =>
        $"Ask the user to run 'tdkd-broker unlock --profile {SafeText.OneLine(profile)}' in their own terminal";
}
