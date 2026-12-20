using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>OpenRouter Decisions, which routes the System One shape to several providers.</summary>
/// <remarks>Checked with a real call.</remarks>
internal sealed class OpenRouterAdapter(string question = ProviderCatalog.QuestionName) : IProviderAdapter
{
    public const string DefaultModel = "typesafe/jev-1.16";

    private static readonly string[] Refusals = ["content_policy_violation", "refusal"];

    // Only the filters of OpenRouter itself describe what they found, and they give no error type.
    private static readonly string[] FindingsOfFilters = ["reasons", "patterns"];

    private static readonly string[] AccountLimits =
    [
        "openrouter_credits", "openrouter_in_flight_budget", "openrouter_key_limit", "openrouter_guardrail_budget",
        "openrouter_workspace_budget",
    ];

    private readonly SystemOneWire _wire = new(SystemOneDialect.Standard, question);

    public UpstreamRequest BuildRequest(DecisionRequest request)
    {
        ClefStateLimit.RequireFitsThroughOpenRouter(request, ModelOf(request));
        return new UpstreamRequest("POST", "/api/v1/decisions", _wire.WriteRequest(request, ModelOf(request)));
    }

    public DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body)
    {
        var response = WireJson.ParseObject(body);

        // A provider behind OpenRouter can still fail after the status was sent, so a successful status may bring an error.
        if (WireJson.Find(response, "error") is not null)
        {
            var error = ReadError(response);
            throw error.Kind == UpstreamErrorKind.Refusal
                ? new ModelRefusedException($"the model or a content filter declined the request{error.Note}")
                : new UpstreamAnswerException($"the provider failed after it had accepted the request{error.Note}");
        }

        // "True when the provider read only a prefix of the state": the answer is about another text than the one that was sent.
        if (WireJson.Find(response, "truncated") is { ValueKind: JsonValueKind.True })
        {
            throw new UpstreamAnswerException("the provider read only the start of the state. Shorten the state");
        }

        return _wire.ReadResponse(request, source, ModelOf(request), response);
    }

    public UpstreamError ReadError(JsonElement response)
    {
        if (WireJson.Find(response, "error") is not { } error || WireJson.Find(error, "metadata") is not { } details)
        {
            return UpstreamError.Unknown;
        }

        if (WireJson.FindCode(details, "limit_source") is { } limit && AccountLimits.Contains(limit))
        {
            return new UpstreamError(UpstreamErrorKind.AccountLimit, limit);
        }

        var type = WireJson.FindCode(details, "error_type");
        if (Refusals.Contains(type))
        {
            return new UpstreamError(UpstreamErrorKind.Refusal, type);
        }

        var isFiltered = FindingsOfFilters.Any(name => WireJson.Find(details, name) is { ValueKind: JsonValueKind.Array });
        return isFiltered
            ? new UpstreamError(UpstreamErrorKind.Refusal, null)
            : new UpstreamError(UpstreamErrorKind.Other, type);
    }

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
