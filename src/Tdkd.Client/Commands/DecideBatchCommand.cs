using System.CommandLine;
using Tdkd.Client.Batch;
using Tdkd.Client.Decisions;
using Tdkd.Client.Transport;

namespace Tdkd.Client.Commands;

internal static class DecideBatchCommand
{
    public static Command Create(ClientContext context)
    {
        var requestFile = ClientOptions.RequestFile("one request JSON with an \"id\" on each line");
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();

        var command = new Command(
            "decide-batch",
            $"Ask one model up to {BatchInput.MaxQuestions} questions, given as JSON Lines, and print a line of JSON for each one as soon as it is settled")
        {
            requestFile,
            provider,
            profile,
        };
        command.SetAction((parsed, cancellationToken) => RunAsync(
            context,
            parsed.InvocationConfiguration,
            parsed.GetValue(requestFile),
            parsed.GetValue(provider),
            parsed.GetValue(profile),
            cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(
        ClientContext context,
        InvocationConfiguration streams,
        string? requestFile,
        string? provider,
        string? profile,
        CancellationToken cancellationToken)
    {
        // Both start before the input is read, because the caller waits for that too.
        var window = new SendWindow(context.Clock, SendWindow.BatchLength);
        using var end = new CancellationTokenSource(BatchRun.MaxDuration, context.Clock);

        var entries = BatchInput.Parse(RequestInput.ReadFileOrInput(context, requestFile));
        var report = new BatchReport([.. entries.Select(entry => entry.Request.Id)], streams.Output, streams.Error);
        return await new BatchRunner(context, window, end.Token).RunAsync(entries, provider, profile, report, cancellationToken);
    }
}
