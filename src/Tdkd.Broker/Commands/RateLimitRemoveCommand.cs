using System.CommandLine;
using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

internal static class RateLimitRemoveCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var level = new RateLimitOptions();
        var command = new DocumentedCommand(
            "rm",
            "Remove the limits for batches of one level",
            """
            Removes both numbers that 'tdkd-broker rate-limit set' stored with the same --profile and --provider. Limits of
            other levels stay, and the next one that has a number counts from the next batch on.

              tdkd-broker rate-limit rm
              tdkd-broker rate-limit rm --provider openrouter
              tdkd-broker rate-limit rm --profile sample-dev --provider openrouter
            """)
        {
            level.Profile,
            level.Provider,
        };
        command.SetAction(parsed =>
        {
            var target = level.Read(parsed);
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();

            var output = parsed.InvocationConfiguration.Output;
            output.WriteLine(
                UserConfigFile.Load(surroundings.Paths.ConfigFile).RemoveRateLimits(target.Profile, target.Provider)
                    ? $"Removed the batch limits {target}."
                    : $"There are no batch limits {target}, so nothing was changed.");
            output.WriteLine(RateLimitOptions.NamesNotChecked);
            return ExitCodes.Success;
        });
        return command;
    }
}
