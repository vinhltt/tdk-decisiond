using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class BudgetSetCommand
{
    public static Command Create()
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
        var requests = new Option<long?>("--requests-per-day")
        {
            Description = "Number of requests allowed per UTC day",
            HelpName = "count",
        };
        var inputTokens = new Option<long?>("--input-tokens-per-day")
        {
            Description = "Number of input tokens allowed per UTC day",
            HelpName = "count",
        };

        var command = new Command("set", "Set the daily limits of one provider in a profile")
        {
            profile,
            provider,
            requests,
            inputTokens,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
