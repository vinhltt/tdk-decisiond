using System.CommandLine;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Commands;

/// <summary>What the service manager runs. It is not for people, so no list of commands shows it.</summary>
internal static class ServiceRunCommand
{
    public static Command Create()
    {
        var command = new Command("run", "Serve as the broker service; only the service manager runs this") { Hidden = true };
        command.SetAction((_, _) => ServiceFlow.RunAsync(ServiceEnvironment.ForProcess()));
        return command;
    }
}
