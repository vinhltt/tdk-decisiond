using System.CommandLine;
using System.Text.Json;
using Tdkd.Client.Decisions;
using Tdkd.Contracts;

namespace Tdkd.Client.Commands;

/// <summary>The common ending of every command that asks a model.</summary>
internal static class AnswerOutput
{
    /// <summary>Asks and prints the answer as one line of JSON. A no and a low score are successful answers too.</summary>
    public static async Task<int> AskAndPrintAsync(
        ClientContext context,
        ParseResult parsed,
        DecisionRequest request,
        string? provider,
        string? profile,
        CancellationToken cancellationToken)
    {
        var answer = await new DecisionRunner(context).RunAsync(request, provider, profile, cancellationToken);
        parsed.InvocationConfiguration.Output.WriteLine(
            JsonSerializer.Serialize(answer, DecisionJsonContext.Default.DecisionAnswer));
        return ExitCodes.Success;
    }
}
