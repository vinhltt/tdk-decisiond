using System.CommandLine;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Commands;

internal static class ScoreCommand
{
    public static Command Create(ClientContext context)
    {
        var question = ClientOptions.Question();
        var levels = ClientOptions.Choices("One level of the scale, from lowest to highest; repeat for each level");
        var stateFile = ClientOptions.StateFile();
        var model = ClientOptions.Model();
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();
        var noFallback = ClientOptions.NoFallback();

        var command = new Command("score", "Rate the content on an ordered scale")
        {
            question,
            levels,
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
                DecisionKind.Score,
                parsed.GetRequiredValue(question),
                parsed.GetRequiredValue(levels),
                parsed.GetValue(stateFile),
                parsed.GetValue(model)),
            new DecisionTarget(parsed.GetValue(provider), parsed.GetValue(profile), parsed.GetValue(noFallback)),
            cancellationToken));
        return command;
    }
}
