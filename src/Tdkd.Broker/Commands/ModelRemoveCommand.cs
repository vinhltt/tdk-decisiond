using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ModelRemoveCommand
{
    public static Command Create()
    {
        var models = new Argument<string[]>("model")
        {
            Description = "Model id to remove",
            Arity = ArgumentArity.OneOrMore,
        };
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

        var command = new Command("rm", "Remove models from the allowlist")
        {
            models,
            profile,
            provider,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
