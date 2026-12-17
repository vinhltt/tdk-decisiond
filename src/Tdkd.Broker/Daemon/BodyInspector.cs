using System.Text.Json;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Daemon;

internal enum ModelLookup
{
    Found,

    /// <summary>The body is a JSON object without a model.</summary>
    Missing,

    /// <summary>The body names a model more than once, in another letter case, or as something other than text.</summary>
    Ambiguous,

    NotJson,
}

internal delegate bool BytesTest(ReadOnlySpan<byte> bytes);

/// <summary>Reads what the broker needs from bodies it otherwise passes on untouched.</summary>
internal static class BodyInspector
{
    private const string ModelProperty = "model";

    /// <summary>
    /// Finds the model a request asks for. A body that names it twice is ambiguous: this reader and the upstream could
    /// pick different ones, and the allowlist would check the wrong one. The same holds for a name such as "Model", because
    /// some JSON libraries ignore the letter case.
    /// </summary>
    public static (ModelLookup Lookup, string? Model) ReadModel(ReadOnlySpan<byte> body)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return (ModelLookup.NotJson, null);
            }

            string? model = null;
            var seen = 0;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                if (!string.Equals(name, ModelProperty, StringComparison.OrdinalIgnoreCase))
                {
                    reader.Skip();
                    continue;
                }

                if (++seen > 1 || name != ModelProperty || reader.TokenType != JsonTokenType.String)
                {
                    return (ModelLookup.Ambiguous, null);
                }

                model = reader.GetString();
            }

            // Reads to the end, so that text after the object counts as invalid and not as a second chance.
            while (reader.Read())
            {
            }

            return model is null ? (ModelLookup.Missing, null) : (ModelLookup.Found, model);
        }
        catch (JsonException)
        {
            return (ModelLookup.NotJson, null);
        }
    }

    /// <summary>
    /// Returns the input tokens an upstream reported, or null when the response does not say.
    /// </summary>
    /// <remarks>
    /// The count is looked up at the top level and inside a <c>result</c> object. Cloudflare wraps some of its responses
    /// that way; whether it wraps this one has not been checked with a real key, so both shapes are accepted.
    /// </remarks>
    public static long? ReadInputTokens(WireFormat format, ReadOnlyMemory<byte> body)
    {
        var property = format == WireFormat.GeminiDecisions ? "total_input_tokens" : "input_tokens";
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return ReadUsage(root, property)
                ?? (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
                    ? ReadUsage(result, property)
                    : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs <paramref name="test"/> on every text of a JSON body that is written with escapes, after resolving them. Text
    /// without escapes reads the same in the raw body. A body that is not JSON has no such text.
    /// </summary>
    public static bool AnyEscapedText(ReadOnlySpan<byte> body, BytesTest test)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            while (reader.Read())
            {
                if (reader.ValueIsEscaped)
                {
                    // Resolving escapes never makes a text longer.
                    var text = new byte[reader.ValueSpan.Length];
                    if (test(text.AsSpan(0, reader.CopyString(text))))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Not JSON, or an escape that stands for no character.
        }

        return false;
    }

    private static long? ReadUsage(JsonElement container, string property) =>
        container.TryGetProperty("usage", out var usage)
        && usage.ValueKind == JsonValueKind.Object
        && usage.TryGetProperty(property, out var count)
        && count.ValueKind == JsonValueKind.Number
        && count.TryGetInt64(out var tokens)
        && tokens >= 0
            ? tokens
            : null;
}
