using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>Vercel AI Gateway, which puts several decision models behind the OpenAI shape.</summary>
/// <remarks>Written from the provider's documentation; not called with a real key yet.</remarks>
internal sealed class VercelAiGatewayAdapter(string question = ProviderCatalog.QuestionName) : IProviderAdapter
{
    public const string DefaultModel = "typesafe-ai/jev-1.16.0";

    private readonly OpenAiDecisionsWire _wire = new(question);

    public UpstreamRequest BuildRequest(DecisionRequest request) =>
        new("POST", "/v1/decisions", _wire.WriteRequest(request, ModelOf(request)));

    public DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body) =>
        _wire.ReadResponse(request, source, ModelOf(request), WireJson.ParseObject(body));

    public UpstreamErrorKind ReadError(JsonElement response) => OpenAiDecisionsWire.ReadError(response);

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
