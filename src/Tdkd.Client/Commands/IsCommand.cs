using System.CommandLine;

namespace Tdkd.Client.Commands;

internal static class IsCommand
{
    public static Command Create()
    {
        var question = ClientOptions.Question();
        var stateFile = ClientOptions.StateFile();
        var model = ClientOptions.Model();
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();

        var command = new Command("is", "Ask how likely a statement is true")
        {
            question,
            stateFile,
            model,
            provider,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
