using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>
/// Gemini Decisions, a Beta API. Also serves declared endpoints of this format, which use the same path. The response names no
/// model, so the answer carries the requested one.
/// </summary>
/// <remarks>Written from the provider's documentation; not called with a real key yet.</remarks>
internal sealed class GeminiAdapter(string question = ProviderCatalog.QuestionName) : IProviderAdapter
{
    public const string DefaultModel = "gemini-decision-2";

    private readonly SystemOneWire _wire = new(SystemOneDialect.Gemini, question);

    public UpstreamRequest BuildRequest(DecisionRequest request) =>
        new("POST", "/v1beta/decisions", _wire.WriteRequest(request, ModelOf(request)));

    public DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body)
    {
        var response = WireJson.ParseObject(body);
        if (IsBlocked(response))
        {
            throw new ModelRefusedException("the provider's content filter blocked the request");
        }

        return _wire.ReadResponse(request, source, ModelOf(request), response);
    }

    /// <summary>A blocked request has no answers and a reason in its feedback.</summary>
    private static bool IsBlocked(JsonElement response) =>
        WireJson.Find(response, "prompt_feedback") is { } feedback && WireJson.Find(feedback, "block_reason") is not null;

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
