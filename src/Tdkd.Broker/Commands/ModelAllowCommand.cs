using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ModelAllowCommand
{
    public static Command Create()
    {
        var models = new Argument<string[]>("model")
        {
            Description = "Model id to allow",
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

        var command = new Command("allow", "Allow models; once one is allowed, every other model is refused")
        {
            models,
            profile,
            provider,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
