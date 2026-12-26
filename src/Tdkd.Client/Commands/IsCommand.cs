using System.CommandLine;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Commands;

internal static class IsCommand
{
    public static Command Create(ClientContext context)
    {
        var question = ClientOptions.Question();
        var stateFile = ClientOptions.StateFile();
        var model = ClientOptions.Model();
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();
        var noFallback = ClientOptions.NoFallback();

        var command = new Command("is", "Ask how likely a statement is true")
        {
            question,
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
                DecisionKind.Noul,
                parsed.GetRequiredValue(question),
                null,
                parsed.GetValue(stateFile),
                parsed.GetValue(model)),
            new DecisionTarget(parsed.GetValue(provider), parsed.GetValue(profile), parsed.GetValue(noFallback)),
            cancellationToken));
        return command;
    }
}
