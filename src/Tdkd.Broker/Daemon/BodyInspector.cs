using System.Globalization;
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

/// <summary>Reads what the broker needs from bodies it otherwise passes on untouched.</summary>
internal static class BodyInspector
{
    private const string ModelProperty = "model";
    private const int MaxCodeLength = 64;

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
        catch (Exception exception) when (IsUnreadable(exception))
        {
            return (ModelLookup.NotJson, null);
        }
    }

    /// <summary>
    /// True when the body is one JSON object and every field at its top is one of <paramref name="fields"/>, in exactly that
    /// spelling.
    /// </summary>
    public static bool HasOnlyFields(ReadOnlySpan<byte> body, IReadOnlyList<string> fields)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (!fields.Contains(reader.GetString(), StringComparer.Ordinal))
                {
                    return false;
                }

                reader.Skip();
            }

            // Reads to the end, so that a second object after the first one is found.
            while (reader.Read())
            {
            }

            return true;
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            return false;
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
        catch (Exception exception) when (IsUnreadable(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// Returns the code that a provider gave its error, the most specific one first, or null when there is none. The HTTP status
    /// repeated as a code says nothing new, so it is passed over.
    /// </summary>
    public static string? ReadErrorCode(ReadOnlyMemory<byte> body, int status)
    {
        var repeatedStatus = status.ToString(CultureInfo.InvariantCulture);
        try
        {
            using var document = JsonDocument.Parse(body);
            return ErrorCodes(document.RootElement).FirstOrDefault(code => code is not null && code != repeatedStatus);
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            return null;
        }
    }

    private static IEnumerable<string?> ErrorCodes(JsonElement root)
    {
        if (Find(root, "error") is { } error)
        {
            if (Find(error, "metadata") is { } metadata)
            {
                yield return FindCode(metadata, "limit_source");
                yield return FindCode(metadata, "error_type");
            }

            yield return FindCode(error, "code");
            yield return FindCode(error, "type");
        }

        if (Find(root, "errors") is { ValueKind: JsonValueKind.Array } errors)
        {
            foreach (var item in errors.EnumerateArray())
            {
                yield return FindCode(item, "code");
            }
        }
    }

    /// <summary>Another property whose name is not valid text does not hide the one that is looked for.</summary>
    private static JsonElement? Find(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement? found = null;
        foreach (var property in parent.EnumerateObject())
        {
            try
            {
                found = property.NameEquals(name) ? property.Value : found;
            }
            catch (InvalidOperationException)
            {
                // Not a name this program looks for.
            }
        }

        return found;
    }

    /// <summary>
    /// Returns a number or a name in snake case. Anything else is free text, which may hold whatever the provider quotes, so it
    /// counts as absent. The client has the same rule for the codes that it shows.
    /// </summary>
    private static string? FindCode(JsonElement parent, string name)
    {
        if (Find(parent, name) is not { ValueKind: JsonValueKind.String or JsonValueKind.Number } value)
        {
            return null;
        }

        var code = value.GetRawText().Trim('"');
        return code.Length is > 0 and <= MaxCodeLength
            && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_')
            ? code
            : null;
    }

    /// <summary>
    /// The body is not JSON, or a name or text in it has half a surrogate pair, which stands for no character. The second is
    /// valid JSON and is noticed only when that text is read, so it has an exception of its own.
    /// </summary>
    private static bool IsUnreadable(Exception exception) => exception is JsonException or InvalidOperationException;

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
