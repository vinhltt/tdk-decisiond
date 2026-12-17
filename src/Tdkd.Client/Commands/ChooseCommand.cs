using System.CommandLine;

namespace Tdkd.Client.Commands;

internal static class ChooseCommand
{
    public static Command Create()
    {
        var question = ClientOptions.Question();
        var options = ClientOptions.Choices("One option to choose from, named by its content; repeat for each option");
        var stateFile = ClientOptions.StateFile();
        var model = ClientOptions.Model();
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();

        var command = new Command("choose", "Ask which of several options fits best")
        {
            question,
            options,
            stateFile,
            model,
            provider,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
