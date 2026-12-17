using System.CommandLine;

namespace Tdkd.Client.Commands;

internal static class ScoreCommand
{
    public static Command Create()
    {
        var question = ClientOptions.Question();
        var levels = ClientOptions.Choices("One level of the scale, from lowest to highest; repeat for each level");
        var stateFile = ClientOptions.StateFile();
        var model = ClientOptions.Model();
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();

        var command = new Command("score", "Rate the content on an ordered scale")
        {
            question,
            levels,
            stateFile,
            model,
            provider,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
