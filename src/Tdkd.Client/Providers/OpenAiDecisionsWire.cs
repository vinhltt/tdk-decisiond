using System.Globalization;
using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>
/// The body shape of the OpenAI Decisions API: <c>questions</c> and <c>answers</c> are arrays whose items have a
/// <c>name</c>, and a yes or no question has type <c>predicate</c>.
/// </summary>
/// <param name="question">Name of the single question in the request and in the response.</param>
internal sealed class OpenAiDecisionsWire(string question)
{
    private const string RefusedByPolicy = "misalignment_policy_violation";

    private static readonly string[] AccountLimits =
    [
        "credit_balance_exhausted",
        "organization_spend_limit_exceeded",
        "project_spend_limit_exceeded",
        "api_key_spend_limit_exceeded",
        "organization_usage_limit_exceeded",
        "insufficient_quota", // The type of all of these, and of those that may be added.
        "quota_for_entity_exceeded", // Vercel AI Gateway, which also passes on the errors of the provider behind it.
    ];

    public ReadOnlyMemory<byte> WriteRequest(DecisionRequest request, string model) => WireJson.Write(json =>
    {
        json.WriteStartObject();
        json.WriteString("model", model);

        // The API also has a part type for JSON data, but that one refuses an array whose items are not objects and is
        // rendered as text for the model anyway.
        json.WriteString("input", request.State.ValueKind == JsonValueKind.String
            ? request.State.GetString()
            : request.State.GetRawText());

        json.WriteStartArray("questions");
        json.WriteStartObject();
        json.WriteString("type", TypeOf(request.Kind));
        json.WriteString("name", question);
        json.WriteString("instructions", request.Question);
        WriteOptions(json, request);
        json.WriteEndObject();
        json.WriteEndArray();
        json.WriteEndObject();
    });

    public DecisionAnswer ReadResponse(
        DecisionRequest request, AnswerSource source, string requestedModel, JsonElement response)
    {
        var answer = FindAnswer(response);
        var type = WireJson.FindText(answer, "type");
        if (type == "refusal")
        {
            throw new ModelRefusedException("the model declined to answer this question");
        }

        if (type != TypeOf(request.Kind))
        {
            throw new UpstreamAnswerException("the answer has a different type than the question");
        }

        var builder = new AnswerBuilder(
            request, source, WireJson.FindText(response, "model") ?? requestedModel, ReadUsage(response));
        return request.Kind switch
        {
            DecisionKind.Noul => builder.Noul(WireJson.RequireNumber(answer, "probability")),
            DecisionKind.Choice => builder.Choice(
                WireJson.FindText(answer, "choice") ?? throw new UpstreamAnswerException("the answer has no \"choice\""),
                ReadProbabilities(answer, item => WireJson.FindText(item, "value"))),
            _ => builder.Score(
                WireJson.RequireNumber(answer, "score"),
                ReadProbabilities(
                    answer, item => WireJson.FindCount(item, "value")?.ToString(CultureInfo.InvariantCulture))),
        };
    }

    public static UpstreamError ReadError(JsonElement response)
    {
        if (WireJson.Find(response, "error") is not { } error)
        {
            return UpstreamError.Unknown;
        }

        var type = WireJson.FindCode(error, "type");
        var code = WireJson.FindCode(error, "code") ?? type;
        if (code == RefusedByPolicy)
        {
            return new UpstreamError(UpstreamErrorKind.Refusal, code);
        }

        return AccountLimits.FirstOrDefault(known => known == code || known == type) is { } limit
            ? new UpstreamError(UpstreamErrorKind.AccountLimit, limit)
            : new UpstreamError(UpstreamErrorKind.Other, code);
    }

    private static string TypeOf(DecisionKind kind) => kind switch
    {
        DecisionKind.Noul => "predicate",
        DecisionKind.Choice => "choice",
        DecisionKind.Score => "score",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of question"),
    };

    private static void WriteOptions(Utf8JsonWriter json, DecisionRequest request)
    {
        if (request.Kind == DecisionKind.Noul)
        {
            return;
        }

        var (list, name) = request.Kind == DecisionKind.Choice ? ("choices", "value") : ("levels", "label");
        json.WriteStartArray(list);
        foreach (var option in request.Options ?? [])
        {
            json.WriteStartObject();
            json.WriteString(name, option.Name);
            if (option.Description is { } description)
            {
                json.WriteString("description", description);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private JsonElement FindAnswer(JsonElement response)
    {
        if (WireJson.Find(response, "answers") is { ValueKind: JsonValueKind.Array } answers)
        {
            foreach (var answer in answers.EnumerateArray())
            {
                if (WireJson.FindText(answer, "name") == question)
                {
                    return answer;
                }
            }
        }

        throw new UpstreamAnswerException("the response has no answer to the question");
    }

    private static Dictionary<string, double> ReadProbabilities(JsonElement answer, Func<JsonElement, string?> keyOf)
    {
        var probabilities = new Dictionary<string, double>(StringComparer.Ordinal);
        if (WireJson.Find(answer, "probabilities") is { ValueKind: JsonValueKind.Array } reported)
        {
            foreach (var item in reported.EnumerateArray())
            {
                if (keyOf(item) is { } key)
                {
                    probabilities[key] = WireJson.RequireNumber(item, "probability");
                }
            }
        }

        return probabilities;
    }

    private static TokenUsage? ReadUsage(JsonElement response) =>
        WireJson.Find(response, "usage") is { } usage && WireJson.FindCount(usage, "input_tokens") is { } input
            ? new TokenUsage { InputTokens = input, OutputTokens = WireJson.FindCount(usage, "output_tokens") }
            : null;
}
