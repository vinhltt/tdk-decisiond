using Tdkd.Client.Decisions;
using Tdkd.Client.Providers;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Commands;

/// <summary>Takes one request from validation to the typed answer.</summary>
internal sealed class DecisionRunner(ClientContext context)
{
    // A local endpoint uses no key and no budget, so its answers belong to no profile when none is selected.
    private const string NoProfile = "none";

    /// <param name="provider">Value of <c>--provider</c>; null uses the default of the profile.</param>
    /// <param name="profile">Value of <c>--profile</c>; null uses the profile of the directory.</param>
    public async Task<DecisionAnswer> RunAsync(
        DecisionRequest request, string? provider, string? profile, CancellationToken cancellationToken)
    {
        DecisionRequestValidator.Validate(request);
        using var session = new ClientSession(context, profile);
        return provider is not null && session.FindLocalEndpoint(provider) is var (endpoint, origin)
            ? await AskLocalEndpointAsync(request, endpoint, origin, session.Selected?.Name ?? NoProfile, cancellationToken)
            : await AskThroughBrokerAsync(request, session, provider, cancellationToken);
    }

    private async Task<DecisionAnswer> AskThroughBrokerAsync(
        DecisionRequest request, ClientSession session, string? provider, CancellationToken cancellationToken)
    {
        var profile = await session.RequireProfileAsync(cancellationToken);
        var binding = BindingChoice.Find(profile, provider, session.Broker.Guidance);
        return await AskAsync(
            BindingChoice.AdapterFor(binding).Adapter,
            request with { Model = request.Model ?? BindingChoice.DefaultModel(binding) },
            new AnswerSource(binding.Name, profile.Name),
            (upstream, token) => session.Broker.ForwardAsync(profile.Name, binding.Name, upstream, token),
            cancellationToken);
    }

    private async Task<DecisionAnswer> AskLocalEndpointAsync(
        DecisionRequest request,
        LocalEndpoint endpoint,
        UpstreamOrigin origin,
        string profile,
        CancellationToken cancellationToken)
    {
        using var client = new LocalEndpointClient(origin);
        return await AskAsync(
            ProviderCatalog.ForEndpoint(endpoint.Format).Adapter,
            request with { Model = request.Model ?? endpoint.Model },
            new AnswerSource(endpoint.Name, profile),
            client.SendAsync,
            cancellationToken);
    }

    private async Task<DecisionAnswer> AskAsync(
        IProviderAdapter adapter,
        DecisionRequest request,
        AnswerSource source,
        Func<UpstreamRequest, CancellationToken, Task<UpstreamResponse>> sendAsync,
        CancellationToken cancellationToken)
    {
        var upstream = adapter.BuildRequest(request);
        var body = await UpstreamCall.SendAsync(
            source.Provider, token => sendAsync(upstream, token), adapter.ReadError, context.Delay, cancellationToken);
        return adapter.ParseResponse(request, source, body);
    }
}
