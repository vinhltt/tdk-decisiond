using System.CommandLine;

namespace Tdkd.Client.Commands;

internal static class StatusCommand
{
    public static Command Create()
    {
        var profile = ClientOptions.Profile();

        var command = new Command("status", "Show the broker state, the protection level, the selected profile and the providers")
        {
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
