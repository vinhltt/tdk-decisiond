using System.CommandLine;
using System.Text.Json;
using Tdkd.Client.Decisions;
using Tdkd.Client.Transport;
using Tdkd.Contracts;

namespace Tdkd.Client.Commands;

/// <summary>The common ending of every command that asks a model.</summary>
internal static class AnswerOutput
{
    /// <summary>Asks and prints the answer as one line of JSON. A no and a low score are successful answers too.</summary>
    /// <param name="readRequest">Reads what to judge. Its time counts as a part of the command.</param>
    public static async Task<int> AskAndPrintAsync(
        ClientContext context,
        ParseResult parsed,
        Func<DecisionRequest> readRequest,
        DecisionTarget target,
        CancellationToken cancellationToken)
    {
        var window = new SendWindow(context.Clock);
        var streams = parsed.InvocationConfiguration;
        var answer = await new DecisionRunner(context, window, streams.Error).RunAsync(readRequest(), target, cancellationToken);
        streams.Output.WriteLine(JsonSerializer.Serialize(answer, DecisionJsonContext.Default.DecisionAnswer));
        return ExitCodes.Success;
    }
}
