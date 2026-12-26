using System.CommandLine;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Commands;

internal static class DecideCommand
{
    public static Command Create(ClientContext context)
    {
        var requestFile = ClientOptions.RequestFile("the request JSON");
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();
        var noFallback = ClientOptions.NoFallback();

        var command = new Command("decide", "Send one request as JSON, from standard input or a file, and print the answer as JSON")
        {
            requestFile,
            provider,
            profile,
            noFallback,
        };
        command.SetAction((parsed, cancellationToken) => AnswerOutput.AskAndPrintAsync(
            context,
            parsed,
            () => RequestInput.ParseRequest(RequestInput.ReadFileOrInput(context, parsed.GetValue(requestFile))),
            new DecisionTarget(parsed.GetValue(provider), parsed.GetValue(profile), parsed.GetValue(noFallback)),
            cancellationToken));
        return command;
    }
}
