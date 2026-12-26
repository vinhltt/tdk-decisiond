using System.CommandLine;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Commands;

internal static class DecideCommand
{
    public static Command Create(ClientContext context)
    {
        var requestFile = new Option<string>("--request-file")
        {
            Description = "File with the request JSON; standard input is read when this is omitted",
            HelpName = "path",
        };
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
            () => RequestInput.ParseRequest(ReadRequest(context, parsed.GetValue(requestFile))),
            new DecisionTarget(parsed.GetValue(provider), parsed.GetValue(profile), parsed.GetValue(noFallback)),
            cancellationToken));
        return command;
    }

    private static string ReadRequest(ClientContext context, string? file)
    {
        if (file is not null)
        {
            return RequestInput.ReadFile(file);
        }

        using var input = context.OpenStandardInput();
        return RequestInput.ReadText(input, "standard input");
    }
}
