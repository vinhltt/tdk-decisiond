using System.CommandLine;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Commands;

internal static class ChooseCommand
{
    public static Command Create(ClientContext context)
    {
        var question = ClientOptions.Question();
        var options = ClientOptions.Choices("One option to choose from, named by its content; repeat for each option");
        var stateFile = ClientOptions.StateFile();
        var model = ClientOptions.Model();
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();
        var noFallback = ClientOptions.NoFallback();

        var command = new Command("choose", "Ask which of several options fits best")
        {
            question,
            options,
            stateFile,
            model,
            provider,
            profile,
            noFallback,
        };
        command.SetAction((parsed, cancellationToken) => AnswerOutput.AskAndPrintAsync(
            context,
            parsed,
            () => ClientOptions.RequestFrom(
                DecisionKind.Choice,
                parsed.GetRequiredValue(question),
                parsed.GetRequiredValue(options),
                parsed.GetValue(stateFile),
                parsed.GetValue(model)),
            new DecisionTarget(parsed.GetValue(provider), parsed.GetValue(profile), parsed.GetValue(noFallback)),
            cancellationToken));
        return command;
    }
}
