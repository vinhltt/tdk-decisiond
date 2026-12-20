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

    private const string DailyQuota = "quota_exceeded";

    // The group "Generation blocked codes" of the error reference.
    private static readonly string[] Refusals =
    [
        "safety", "recitation", "language", "prohibited_content", "spii", "blocklist", "image_safety",
        "image_prohibited_content", "image_recitation", "image_other", "content_blocked",
    ];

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

    public UpstreamError ReadError(JsonElement response)
    {
        var code = WireJson.Find(response, "error") is { } error ? WireJson.FindCode(error, "code") : null;
        var kind = Refusals.Contains(code) ? UpstreamErrorKind.Refusal
            : code == DailyQuota ? UpstreamErrorKind.AccountLimit
            : UpstreamErrorKind.Other;
        return new UpstreamError(kind, code);
    }

    /// <summary>A blocked request has no answers and a reason in its feedback.</summary>
    private static bool IsBlocked(JsonElement response) =>
        WireJson.Find(response, "prompt_feedback") is { } feedback && WireJson.Find(feedback, "block_reason") is not null;

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
