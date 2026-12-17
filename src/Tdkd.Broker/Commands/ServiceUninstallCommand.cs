using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ServiceUninstallCommand
{
    public static Command Create()
    {
        var command = new Command("uninstall", "Stop the broker service and remove everything it installed");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
