using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ProvisionCommand
{
    public static Command Create()
    {
        var command = new Command("provision", "Store a key for the broker service; needs administrator rights");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
