using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ServiceStatusCommand
{
    public static Command Create()
    {
        var command = new Command("status", "Show whether the broker service is installed and running");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
