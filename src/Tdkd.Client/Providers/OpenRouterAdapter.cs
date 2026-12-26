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
            throw ReadError(response) == UpstreamErrorKind.Refusal
                ? new ModelRefusedException("the model or a content filter declined the request")
                : new UpstreamAnswerException("the provider failed after it had accepted the request");
        }

        // "True when the provider read only a prefix of the state": the answer is about another text than the one that was sent.
        if (WireJson.Find(response, "truncated") is { ValueKind: JsonValueKind.True })
        {
            throw new UpstreamAnswerException("the provider read only the start of the state. Shorten the state");
        }

        return _wire.ReadResponse(request, source, ModelOf(request), response);
    }

    public UpstreamErrorKind ReadError(JsonElement response)
    {
        if (WireJson.Find(response, "error") is not { } error || WireJson.Find(error, "metadata") is not { } details)
        {
            return UpstreamErrorKind.Other;
        }

        if (AccountLimits.Contains(WireJson.FindCode(details, "limit_source")))
        {
            return UpstreamErrorKind.AccountLimit;
        }

        var isRefused = Refusals.Contains(WireJson.FindCode(details, "error_type"))
            || FindingsOfFilters.Any(name => WireJson.Find(details, name) is { ValueKind: JsonValueKind.Array });
        return isRefused ? UpstreamErrorKind.Refusal : UpstreamErrorKind.Other;
    }

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
