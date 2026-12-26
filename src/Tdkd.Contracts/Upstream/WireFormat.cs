using System.Text.Json.Serialization;

namespace Tdkd.Contracts.Upstream;

/// <summary>Request and response shapes the client can speak. A declared endpoint picks one of them.</summary>
/// <remarks>
/// The broker reads only the names at the top of the request and the value of <c>model</c>. From the response it reads only the
/// input token count in <c>usage</c> and, when the provider reports an error, the code of that error.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<WireFormat>))]
public enum WireFormat
{
    /// <summary>
    /// Content in <c>state</c>; <c>questions</c> and <c>answers</c> are objects keyed by question name; a yes or no question
    /// has type <c>noul</c>; the count is <c>usage.input_tokens</c>.
    /// </summary>
    [JsonStringEnumMemberName("systemone")]
    SystemOne,

    /// <summary>
    /// Content in <c>input</c>; <c>questions</c> and <c>answers</c> are arrays whose items have a <c>name</c>; a yes or no
    /// question has type <c>predicate</c>; an answer may be a refusal; the count is <c>usage.input_tokens</c>.
    /// </summary>
    [JsonStringEnumMemberName("openai-decisions")]
    OpenAiDecisions,

    /// <summary>
    /// Like <see cref="SystemOne"/>, but the content is in <c>input</c>, the response names no model, and the count is
    /// <c>usage.total_input_tokens</c>.
    /// </summary>
    [JsonStringEnumMemberName("gemini-decisions")]
    GeminiDecisions,
}

/// <summary>Names and routes that follow from a wire format.</summary>
public static class WireFormats
{
    /// <summary>The spelling used in JSON and on the command line.</summary>
    public static string NameOf(WireFormat format) => format switch
    {
        WireFormat.SystemOne => "systemone",
        WireFormat.OpenAiDecisions => "openai-decisions",
        WireFormat.GeminiDecisions => "gemini-decisions",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown wire format"),
    };

    public static bool TryParse(string name, out WireFormat format)
    {
        foreach (var candidate in Enum.GetValues<WireFormat>())
        {
            if (NameOf(candidate) == name)
            {
                format = candidate;
                return true;
            }
        }

        format = default;
        return false;
    }

    /// <summary>
    /// Every field the client puts at the top of a request. With a list of allowed models, the broker refuses a request that
    /// has any other, because it could name further models, as <c>models</c> does where a provider can fall back to others.
    /// </summary>
    public static IReadOnlyList<string> RequestFields(WireFormat format) => format switch
    {
        WireFormat.SystemOne => ["model", "state", "questions"],
        WireFormat.OpenAiDecisions or WireFormat.GeminiDecisions => ["model", "input", "questions"],
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown wire format"),
    };

    /// <summary>The only routes the broker opens on a declared endpoint that uses <paramref name="format"/>.</summary>
    public static IReadOnlyList<RouteTemplate> EndpointRoutes(WireFormat format) => format switch
    {
        WireFormat.SystemOne => [new("POST", "/v1/systemone"), new("GET", "/v1/models")],
        WireFormat.OpenAiDecisions => [new("POST", "/v1/decisions")],
        WireFormat.GeminiDecisions => [new("POST", "/v1beta/decisions")],
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown wire format"),
    };
}
