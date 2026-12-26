using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Commands;

internal static class RateLimitSetCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var level = new RateLimitOptions();
        var maxParallel = new Option<int?>("--max-parallel")
        {
            Description = $"Questions that wait for an answer at the same time, 1 to {RateLimits.LargestMaxParallel}",
            HelpName = "count",
            CustomParser = result => ParseNumber(result, 1, RateLimits.LargestMaxParallel),
        };
        var requestsPerMinute = new Option<int?>("--requests-per-minute")
        {
            Description = $"Requests that start in any 60 seconds, up to {RateLimits.LargestRequestsPerMinute}, or 0 for no limit",
            HelpName = "count",
            CustomParser = result => ParseNumber(result, 0, RateLimits.LargestRequestsPerMinute),
        };

        var command = new DocumentedCommand(
            "set",
            "Set how fast tdkd decide-batch may ask",
            $"""
            Give one of the two numbers or both; the other one stays as it is. They count for every provider, with --provider
            for one provider or endpoint, and with --profile as well for that provider in one profile. For each number, the
            most exact level that has it counts. Without any, a batch asks {RateLimits.DefaultMaxParallel} questions at a time, with no limit per minute.

            These limits make a batch wait. To limit what a day can cost, use 'tdkd-broker budget set'.

            They are stored in config.json and count from the next batch on. They hold no secret, so no passphrase is asked.
            They are a setting of your own account, also when the broker is a service, so do not run this command as an
            administrator.

              tdkd-broker rate-limit set --max-parallel 2
              tdkd-broker rate-limit set --provider openrouter --requests-per-minute 20
              tdkd-broker rate-limit set --profile sample-dev --provider openrouter \
                --max-parallel 4
            """)
        {
            level.Profile,
            level.Provider,
            maxParallel,
            requestsPerMinute,
        };
        command.SetAction(parsed =>
        {
            var target = level.Read(parsed);
            var limits = new RateLimits
            {
                MaxParallel = parsed.GetValue(maxParallel),
                RequestsPerMinute = parsed.GetValue(requestsPerMinute),
            };
            if (limits is { MaxParallel: null, RequestsPerMinute: null })
            {
                throw new CommandException("Name a limit with --max-parallel or --requests-per-minute.");
            }

            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();

            var output = parsed.InvocationConfiguration.Output;
            var set = UserConfigFile.Load(surroundings.Paths.ConfigFile).SetRateLimits(target.Profile, target.Provider, limits);
            output.WriteLine($"The batch limits {target} are now: {Describe(set)}.");
            output.WriteLine(RateLimitOptions.NamesNotChecked);
            return ExitCodes.Success;
        });
        return command;
    }

    private static int? ParseNumber(ArgumentResult result, int smallest, int largest)
    {
        if (int.TryParse(result.Tokens.Single().Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number >= smallest && number <= largest)
        {
            return number;
        }

        // The text is not repeated, because it could be a key in the wrong place.
        result.AddError($"This limit is a whole number from {smallest} to {largest}.");
        return null;
    }

    private static string Describe(RateLimits limits)
    {
        const string NotSet = "not set at this level";
        var perMinute = limits.RequestsPerMinute == 0 ? "no limit" : $"{limits.RequestsPerMinute}";
        return $"questions at a time: {(limits.MaxParallel is null ? NotSet : $"{limits.MaxParallel}")}, requests per minute: "
            + (limits.RequestsPerMinute is null ? NotSet : perMinute);
    }
}
