using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ServiceInstallCommand
{
    public static Command Create()
    {
        var command = new Command("install", "Install and start the broker service under its own account");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
