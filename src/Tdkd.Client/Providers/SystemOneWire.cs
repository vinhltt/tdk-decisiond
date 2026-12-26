using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>What differs between the providers that speak the System One shape.</summary>
/// <param name="ContentField">Request field that holds the content to judge.</param>
/// <param name="ContentIsText">True when an object or array has to be sent as its JSON text.</param>
/// <param name="NoDescription">Sent for an option without a description; null writes a JSON null.</param>
internal sealed record SystemOneDialect(
    string ContentField, bool ContentIsText, string? NoDescription, string InputTokensField, string OutputTokensField)
{
    public static SystemOneDialect Standard { get; } = new("state", false, null, "input_tokens", "output_tokens");

    public static SystemOneDialect Gemini { get; } = new("input", true, "", "total_input_tokens", "total_output_tokens");
}

/// <summary>
/// The body shape of System One: <c>questions</c> and <c>answers</c> are objects keyed by question name, and a yes or no
/// question has type <c>noul</c>.
/// </summary>
/// <param name="question">Key of the single question in the request and in the response.</param>
internal sealed class SystemOneWire(SystemOneDialect dialect, string question)
{
    public ReadOnlyMemory<byte> WriteRequest(DecisionRequest request, string model) => WireJson.Write(json =>
    {
        json.WriteStartObject();
        json.WriteString("model", model);
        WriteContent(json, request.State);
        json.WriteStartObject("questions");
        json.WriteStartObject(question);
        json.WriteString("type", TypeOf(request.Kind));
        json.WriteString("instructions", request.Question);
        WriteCriteria(json, request);
        json.WriteEndObject();
        json.WriteEndObject();
        json.WriteEndObject();
    });

    public DecisionAnswer ReadResponse(
        DecisionRequest request, AnswerSource source, string requestedModel, JsonElement response)
    {
        if (WireJson.Find(response, "answers") is not { } answers || WireJson.Find(answers, question) is not { } answer)
        {
            throw new UpstreamAnswerException("the response has no answer to the question");
        }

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
            DecisionKind.Noul => builder.Noul(WireJson.RequireNumber(answer, "noul")),
            DecisionKind.Choice => builder.Choice(
                WireJson.FindText(answer, "choice") ?? throw new UpstreamAnswerException("the answer has no \"choice\""),
                ReadProbabilities(answer)),
            _ => builder.Score(WireJson.RequireNumber(answer, "score"), ReadProbabilities(answer)),
        };
    }

    private static string TypeOf(DecisionKind kind) => kind switch
    {
        DecisionKind.Noul => "noul",
        DecisionKind.Choice => "choice",
        DecisionKind.Score => "score",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of question"),
    };

    private void WriteContent(Utf8JsonWriter json, JsonElement state)
    {
        if (dialect.ContentIsText && state.ValueKind != JsonValueKind.String)
        {
            json.WriteString(dialect.ContentField, state.GetRawText());
            return;
        }

        json.WritePropertyName(dialect.ContentField);
        state.WriteTo(json);
    }

    private void WriteCriteria(Utf8JsonWriter json, DecisionRequest request)
    {
        var options = request.Options ?? [];
        switch (request.Kind)
        {
            case DecisionKind.Choice:
                json.WriteStartObject("criteria");
                foreach (var option in options)
                {
                    json.WriteString(option.Name, option.Description ?? dialect.NoDescription);
                }

                json.WriteEndObject();
                break;

            case DecisionKind.Score:
                // A level has no name on this wire, only a text, so the name is put in front of the description.
                json.WriteStartArray("criteria");
                foreach (var level in options)
                {
                    json.WriteStringValue(level.Description is null ? level.Name : $"{level.Name}: {level.Description}");
                }

                json.WriteEndArray();
                break;
        }
    }

    private static Dictionary<string, double> ReadProbabilities(JsonElement answer)
    {
        var probabilities = new Dictionary<string, double>(StringComparer.Ordinal);
        if (WireJson.Find(answer, "probabilities") is { ValueKind: JsonValueKind.Object } reported)
        {
            foreach (var item in reported.EnumerateObject())
            {
                probabilities[NameOf(item)] = WireJson.NumberOf(item.Value, "probabilities");
            }
        }

        return probabilities;
    }

    private static string NameOf(JsonProperty item)
    {
        try
        {
            return item.Name;
        }
        catch (InvalidOperationException exception)
        {
            throw new UpstreamAnswerException("the answer has a name that is not valid text in \"probabilities\"", exception);
        }
    }

    private TokenUsage? ReadUsage(JsonElement response) =>
        WireJson.Find(response, "usage") is { } usage && WireJson.FindCount(usage, dialect.InputTokensField) is { } input
            ? new TokenUsage { InputTokens = input, OutputTokens = WireJson.FindCount(usage, dialect.OutputTokensField) }
            : null;
}
