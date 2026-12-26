using System.CommandLine;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Commands;

/// <summary>Names one level of the limits for batches. The commands that change and remove it read the same.</summary>
internal sealed class RateLimitOptions
{
    /// <summary>Said by both commands, because neither of them opens the vault.</summary>
    public static readonly string NamesNotChecked =
        "This command does not open the vault, so it cannot tell whether such a profile, provider or endpoint exists. To see the "
        + $"limits of every unlocked provider:{Environment.NewLine}  tdkd status";

    public Option<string> Profile { get; } = new("--profile")
    {
        Description = "Profile in which the limits count; needs --provider as well",
        HelpName = "name",
    };

    public Option<string> Provider { get; } = new("--provider")
    {
        Description = "Provider or endpoint for which the limits count; every one of them when this is omitted",
        HelpName = "name",
    };

    /// <exception cref="CommandException">A name is not valid, or a profile is named without a provider.</exception>
    public Level Read(ParseResult parsed)
    {
        var profile = parsed.GetValue(Profile) is { } name ? ProfileBindCommand.RequireName(name) : null;
        if (parsed.GetValue(Provider) is not { } provider)
        {
            return profile is null
                ? new Level(null, null)
                : throw new CommandException(
                    "Limits in a profile are for one provider, because each provider has its own rate limit. Add --provider, or "
                    + "leave out --profile to set the limits for every provider in every profile.");
        }

        // The name is not repeated, because it could be a key in the wrong place.
        return EntryName.IsValid(provider)
            ? new Level(profile, BindingNames.Canonical(provider))
            : throw new CommandException($"That is not a valid name of a provider or endpoint. A name has {EntryName.Rule}.");
    }

    /// <param name="Profile">Null when the level counts in every profile.</param>
    /// <param name="Provider">Null when the level counts for every provider.</param>
    internal sealed record Level(string? Profile, string? Provider)
    {
        /// <summary>Worded to follow "the batch limits".</summary>
        public override string ToString() => (Profile, Provider) switch
        {
            (null, null) => "for every provider",
            (null, _) => $"for {Provider} in every profile",
            _ => $"for {Provider} in profile {Profile}",
        };
    }
}
