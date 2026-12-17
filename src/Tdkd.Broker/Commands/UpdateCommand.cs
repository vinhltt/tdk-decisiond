using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class UpdateCommand
{
    public static Command Create()
    {
        var version = new Option<string>("--version")
        {
            Description = "Version to install instead of the newest one, for example 1.0.0",
            HelpName = "version",
        };
        var force = new Option<bool>("--force")
        {
            Description = "Install even when this version is already installed",
        };

        var command = new Command("update", "Download, verify and install a release; replaces both programs")
        {
            version,
            force,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
