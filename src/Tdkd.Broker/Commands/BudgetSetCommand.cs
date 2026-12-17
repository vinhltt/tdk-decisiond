using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class BudgetSetCommand
{
    private const string NoLimit = "none";

    /// <summary>What one option asks for. <paramref name="Value"/> is null when the limit is to be removed.</summary>
    private sealed record NewLimit(long? Value);

    public static Command Create(Func<CommandEnvironment> environment)
    {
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
        var requests = new Option<NewLimit?>("--requests-per-day")
        {
            Description = "Number of requests allowed per UTC day, or none for no limit",
            HelpName = "count",
            CustomParser = ParseLimit,
        };
        var inputTokens = new Option<NewLimit?>("--input-tokens-per-day")
        {
            Description = "Number of input tokens allowed per UTC day, or none for no limit",
            HelpName = "count",
            CustomParser = ParseLimit,
        };

        var command = new DocumentedCommand(
            "set",
            "Set the daily limits of one provider in a profile",
            """
            Give one of the two limits or both; the other one stays as it is. When a limit is reached, the broker refuses
            further requests until the next day begins in UTC. Zero refuses every request.

            The count starts again when you lock the broker.

              tdkd-broker budget set --profile sample-dev --provider openrouter \
                --requests-per-day 200
              tdkd-broker budget set --profile sample-dev --provider openrouter \
                --input-tokens-per-day none
            """)
        {
            profile,
            provider,
            requests,
            inputTokens,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) =>
        {
            var (newRequests, newTokens) = (parsed.GetValue(requests), parsed.GetValue(inputTokens));
            if (newRequests is null && newTokens is null)
            {
                throw new CommandException("Name a limit with --requests-per-day or --input-tokens-per-day.");
            }

            return OpenVault.RunAsync(parsed, environment(), vault =>
            {
                var changed = vault.RequireProfile(parsed.GetRequiredValue(profile));
                var binding = OpenVault.RequireBinding(changed, parsed.GetRequiredValue(provider));
                binding.Budget = new BudgetLimit(
                    newRequests is null ? binding.Budget.RequestsPerDay : newRequests.Value,
                    newTokens is null ? binding.Budget.InputTokensPerDay : newTokens.Value);
                vault.Save();
                vault.Output.WriteLine(
                    $"{binding.Name} in profile {changed.Name} now allows per UTC day: "
                    + $"{Describe(binding.Budget.RequestsPerDay, "requests")} and "
                    + $"{Describe(binding.Budget.InputTokensPerDay, "input tokens")}.");
            });
        });
        return command;
    }

    private static NewLimit? ParseLimit(ArgumentResult result)
    {
        var text = result.Tokens.Single().Value;
        if (text == NoLimit)
        {
            return new NewLimit(null);
        }

        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
        {
            return new NewLimit(count);
        }

        // The text is not repeated, because it could be a key in the wrong place.
        result.AddError("A limit is a whole number, or none.");
        return null;
    }

    private static string Describe(long? limit, string unit) => limit is null
        ? $"any number of {unit}"
        : string.Create(CultureInfo.InvariantCulture, $"{limit} {unit}");
}
