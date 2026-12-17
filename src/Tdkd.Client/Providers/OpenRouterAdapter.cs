using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>OpenRouter Decisions, which routes the System One shape to several providers.</summary>
/// <remarks>Checked with a real call.</remarks>
internal sealed class OpenRouterAdapter(string question = ProviderCatalog.QuestionName) : IProviderAdapter
{
    public const string DefaultModel = "typesafe/jev-1.16";

    private readonly SystemOneWire _wire = new(SystemOneDialect.Standard, question);

    public UpstreamRequest BuildRequest(DecisionRequest request) =>
        new("POST", "/api/v1/decisions", _wire.WriteRequest(request, ModelOf(request)));

    public DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body) =>
        _wire.ReadResponse(request, source, ModelOf(request), WireJson.ParseObject(body));

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
