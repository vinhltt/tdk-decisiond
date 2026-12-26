using Tdkd.Client.Decisions;
using Tdkd.Client.Fallback;
using Tdkd.Client.Providers;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Commands;

/// <summary>Takes one request from validation to the typed answer.</summary>
/// <param name="window">No request is sent after its end.</param>
/// <param name="error">Gets a line for each model of a list that gave no answer.</param>
internal sealed class DecisionRunner(ClientContext context, SendWindow window, TextWriter error)
{
    public async Task<DecisionAnswer> RunAsync(
        DecisionRequest request, DecisionTarget target, CancellationToken cancellationToken)
    {
        DecisionRequestValidator.Validate(request);
        using var session = new ClientSession(context, target.Profile);
        return target.Provider is not null && session.FindLocalEndpoint(target.Provider) is var (endpoint, origin)
            ? await AskLocalEndpointAsync(request, endpoint, origin, session.Selected?.Name, cancellationToken)
            : await AskThroughBrokerAsync(request, session, target, cancellationToken);
    }

    /// <summary>Uses the list of the profile, unless the caller names a provider or a model.</summary>
    private async Task<DecisionAnswer> AskThroughBrokerAsync(
        DecisionRequest request, ClientSession session, DecisionTarget target, CancellationToken cancellationToken)
    {
        var profile = await session.RequireProfileAsync(cancellationToken);
        if (target.Provider is null && request.Model is null && session.ModelOrder is { } order)
        {
            var models = target.NoFallback ? order.Take(1) : order;
            return await new ModelOrderWalk(profile, [.. models], session.Broker.Guidance, window, error)
                .RunAsync(AskBindingAsync, cancellationToken);
        }

        var binding = BindingChoice.Find(profile, target.Provider, session.Broker.Guidance);
        return await AskBindingAsync(binding, request.Model ?? BindingChoice.DefaultModel(binding), cancellationToken);

        Task<DecisionAnswer> AskBindingAsync(BindingStatus asked, string model, CancellationToken token) => AskAsync(
            DecisionRoute.To(asked, model, profile.Name),
            request,
            (upstream, stop) => session.Broker.ForwardAsync(profile.Name, asked.Name, upstream, window, stop),
            token);
    }

    private async Task<DecisionAnswer> AskLocalEndpointAsync(
        DecisionRequest request,
        LocalEndpoint endpoint,
        UpstreamOrigin origin,
        string? profile,
        CancellationToken cancellationToken)
    {
        using var client = new LocalEndpointClient(origin);
        return await AskAsync(
            DecisionRoute.To(endpoint, request.Model, profile), request, client.SendAsync, cancellationToken);
    }

    private async Task<DecisionAnswer> AskAsync(
        DecisionRoute route,
        DecisionRequest request,
        Func<UpstreamRequest, CancellationToken, Task<UpstreamResponse>> sendAsync,
        CancellationToken cancellationToken)
    {
        var upstream = route.BuildRequest(request);
        var response = await UpstreamCall.SendAsync(
            route.Source.Provider,
            token => sendAsync(upstream, token),
            route.Adapter.ReadError,
            window,
            context.Delay,
            cancellationToken);
        return route.ReadAnswer(request, response);
    }
}
