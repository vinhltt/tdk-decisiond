using System.CommandLine;

namespace Tdkd.Client.Commands;

internal static class ModelsCommand
{
    public static Command Create()
    {
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();

        var command = new Command("models", "List the models the selected profile may use")
        {
            provider,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
