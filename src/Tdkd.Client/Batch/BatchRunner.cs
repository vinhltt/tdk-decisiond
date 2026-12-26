using Tdkd.Client.Commands;
using Tdkd.Client.Fallback;
using Tdkd.Client.Profiles;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Batch;

/// <summary>Finds the one model that a batch asks, and lets it answer every question.</summary>
/// <param name="window">No question is sent after its end.</param>
/// <param name="end">Canceled when the command has to end.</param>
internal sealed class BatchRunner(ClientContext context, SendWindow window, CancellationToken end)
{
    /// <param name="entries">Checked already, so all of them name the same model or none.</param>
    /// <param name="provider">Value of <c>--provider</c>; null leaves the choice to the list or the default of the profile.</param>
    /// <param name="profile">Value of <c>--profile</c>; null uses the profile of the directory.</param>
    /// <returns>The exit code of the command.</returns>
    /// <exception cref="ClientException">A question is too long for the model. Nothing was sent then.</exception>
    public async Task<int> RunAsync(
        IReadOnlyList<BatchEntry> entries, string? provider, string? profile, BatchReport report, CancellationToken cancellationToken)
    {
        ClientSession? session = null;
        LocalEndpointClient? local = null;
        try
        {
            RequestPacer pacer;
            List<BatchQuestion> questions;
            try
            {
                session = new ClientSession(context, profile);
                var model = entries[0].Request.Model;
                if (provider is not null && session.FindLocalEndpoint(provider) is var (endpoint, origin))
                {
                    var route = DecisionRoute.To(endpoint, model, session.Selected?.Name);
                    var client = local = new LocalEndpointClient(origin);
                    pacer = CreatePacer(session, route);
                    questions = Prepare(entries, route, upstream => (stop => client.SendAsync(upstream, stop), null));
                }
                else
                {
                    var broker = session.Broker;
                    var route = await FindRouteAsync(session, provider, model, cancellationToken);
                    pacer = CreatePacer(session, route);
                    questions = Prepare(entries, route, upstream =>
                    {
                        var client = broker.ForQuestion(async stop =>
                        {
                            if (!await pacer.StartAgainAsync(context.Delay, stop))
                            {
                                throw BatchRun.LostWithoutTimeLeft();
                            }
                        });
                        return (
                            stop => client.ForwardAsync(route.Source.Profile, route.Source.Provider, upstream, window, stop),
                            client);
                    });
                }
            }
            catch (ClientException failure) when (failure.Kind != FailureKind.StateTooLong)
            {
                report.FailAll(failure);
                return report.Finish();
            }

            await new BatchRun(questions, pacer, window, context.Delay, report, end).RunAsync(cancellationToken);
            return report.Finish();
        }
        finally
        {
            local?.Dispose();
            session?.Dispose();
        }
    }

    /// <summary>
    /// Uses the first entry of the list of the profile, unless the caller names a provider or a model. The other entries are never
    /// asked, because the answers of a batch are compared with each other.
    /// </summary>
    private static async Task<DecisionRoute> FindRouteAsync(
        ClientSession session, string? provider, string? model, CancellationToken cancellationToken)
    {
        var profile = await session.RequireProfileAsync(cancellationToken);
        var guidance = session.Broker.Guidance;
        if (provider is null && model is null && session.ModelOrder is [var first, ..])
        {
            var entry = ModelOrderEntry.ResolveAll([first], profile, guidance)[0];
            return entry.Problem is { } problem
                ? throw problem
                : DecisionRoute.To(entry.Binding!, entry.Model!, profile.Name);
        }

        var binding = BindingChoice.Find(profile, provider, guidance);
        return DecisionRoute.To(binding, model ?? BindingChoice.DefaultModel(binding), profile.Name);
    }

    private RequestPacer CreatePacer(ClientSession session, DecisionRoute route) => new(
        session.LimitsFor(route.Source.Provider, session.Selected?.Name),
        window,
        context.Clock,
        () => TimeSpan.FromMilliseconds(Random.Shared.Next(1000)));

    /// <summary>Translates every question before the first one is sent, because only that shows whether each of them fits.</summary>
    private static List<BatchQuestion> Prepare(
        IReadOnlyList<BatchEntry> entries,
        DecisionRoute route,
        Func<Providers.UpstreamRequest, (Func<CancellationToken, Task<UpstreamResponse>> SendAsync, IDisposable? Connection)> connect)
    {
        var questions = new List<BatchQuestion>();
        foreach (var entry in entries)
        {
            Providers.UpstreamRequest upstream;
            try
            {
                upstream = route.BuildRequest(entry.Request);
            }
            catch (ClientException problem) when (problem.Kind == FailureKind.StateTooLong)
            {
                throw BatchInput.InLine(entry.Line, problem);
            }

            var (sendAsync, connection) = connect(upstream);
            questions.Add(new BatchQuestion(
                sendAsync,
                response => UpstreamFailure.Of(route.Source.Provider, response, route.Adapter.ReadError),
                response => route.ReadAnswer(entry.Request, response),
                connection));
        }

        return questions;
    }
}
