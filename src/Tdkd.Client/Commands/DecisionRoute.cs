using Tdkd.Client.Decisions;
using Tdkd.Client.Providers;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Commands;

/// <summary>Where a question goes: one model of one provider or endpoint, and the adapter that speaks its format.</summary>
/// <param name="Model">Null leaves the choice to the adapter.</param>
internal sealed record DecisionRoute(IProviderAdapter Adapter, string? Model, AnswerSource Source)
{
    // A local endpoint uses no key and no budget, so its answers belong to no profile when none is selected.
    private const string NoProfile = "none";

    public static DecisionRoute To(BindingStatus binding, string model, string profile) =>
        new(BindingChoice.AdapterFor(binding).Adapter, model, new AnswerSource(binding.Name, profile));

    /// <param name="model">What the caller asks for; null uses the model from the settings.</param>
    /// <param name="profile">Null when none is selected.</param>
    public static DecisionRoute To(LocalEndpoint endpoint, string? model, string? profile) => new(
        ProviderCatalog.ForEndpoint(endpoint.Format).Adapter,
        model ?? endpoint.Model,
        new AnswerSource(endpoint.Name, profile ?? NoProfile));

    /// <exception cref="ClientException">It is known without a call that this model cannot judge the request.</exception>
    public UpstreamRequest BuildRequest(DecisionRequest request) => Adapter.BuildRequest(request with { Model = Model });

    /// <param name="response">A response with a successful status.</param>
    /// <exception cref="ClientException">It holds no usable judgment.</exception>
    public DecisionAnswer ReadAnswer(DecisionRequest request, UpstreamResponse response)
    {
        try
        {
            return Adapter.ParseResponse(request with { Model = Model }, Source, response.Body);
        }
        catch (ClientException reason) when (reason is UpstreamAnswerException or ModelRefusedException)
        {
            throw UpstreamFailure.InSuccess(Source.Provider, response, Adapter.ReadError, reason);
        }
    }
}
