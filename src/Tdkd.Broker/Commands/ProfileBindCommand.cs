using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ProfileBindCommand
{
    public static Command Create()
    {
        var path = new Argument<string>("path")
        {
            Description = "Directory that uses the profile",
        };
        var profile = new Argument<string>("profile")
        {
            Description = "Profile to use there",
        };

        var command = new Command("bind", "Use a profile by default inside a directory")
        {
            path,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
