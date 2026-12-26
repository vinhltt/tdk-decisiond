using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>OpenAI Decisions. Also serves declared endpoints of this format, which use the same path.</summary>
/// <remarks>Written from the provider's documentation; not called with a real key yet.</remarks>
internal sealed class OpenAiAdapter(string question = ProviderCatalog.QuestionName) : IProviderAdapter
{
    public const string DefaultModel = "gpt-6-luna";

    private readonly OpenAiDecisionsWire _wire = new(question);

    public UpstreamRequest BuildRequest(DecisionRequest request) =>
        new("POST", "/v1/decisions", _wire.WriteRequest(request, ModelOf(request)));

    public DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body) =>
        _wire.ReadResponse(request, source, ModelOf(request), WireJson.ParseObject(body));

    public UpstreamErrorKind ReadError(JsonElement response) => OpenAiDecisionsWire.ReadError(response);

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
