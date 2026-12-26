using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Tdkd.Client.Providers;

/// <summary>JSON reading and writing shared by the wire formats.</summary>
internal static class WireJson
{
    private const int MaxCodeLength = 64;

    // The bodies never end up in HTML, so text stays readable UTF-8 instead of growing into escape sequences.
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static ReadOnlyMemory<byte> Write(Action<Utf8JsonWriter> writeValue)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writeValue(json);
        }

        return buffer.WrittenMemory;
    }

    /// <exception cref="UpstreamAnswerException">The body is not a JSON object.</exception>
    public static JsonElement ParseObject(ReadOnlySpan<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document.RootElement.Clone();
            }
        }
        catch (JsonException exception)
        {
            throw new UpstreamAnswerException("the response is not JSON", exception);
        }

        throw new UpstreamAnswerException("the response is not a JSON object");
    }

    /// <summary>Returns a property that is present and not null.</summary>
    public static JsonElement? Find(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && FindProperty(parent, name) is { ValueKind: not JsonValueKind.Null } value
            ? value
            : null;

    private static JsonElement? FindProperty(JsonElement parent, string name)
    {
        try
        {
            return parent.TryGetProperty(name, out var value) ? value : null;
        }
        catch (InvalidOperationException)
        {
            // Another property has a name with half a surrogate pair. It must not hide this one, which can be a refusal.
            return FindAmongReadableNames(parent, name);
        }
    }

    private static JsonElement? FindAmongReadableNames(JsonElement parent, string name)
    {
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

    public static string? FindText(JsonElement parent, string name)
    {
        if (Find(parent, name) is not { ValueKind: JsonValueKind.String } value)
        {
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException exception)
        {
            throw new UpstreamAnswerException($"the response has invalid text in \"{name}\"", exception);
        }
    }

    /// <summary>
    /// Returns an error code: a number or a name in snake case. Anything else is free text, which may hold whatever the
    /// provider quotes, so it counts as absent.
    /// </summary>
    public static string? FindCode(JsonElement parent, string name)
    {
        if (Find(parent, name) is not { ValueKind: JsonValueKind.String or JsonValueKind.Number } value)
        {
            return null;
        }

        var code = value.GetRawText().Trim('"');
        return code.Length is > 0 and <= MaxCodeLength
            && code.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '_')
            ? code
            : null;
    }

    public static long? FindCount(JsonElement parent, string name) =>
        Find(parent, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var count) ? count : null;

    /// <exception cref="UpstreamAnswerException">The property is missing or is not a finite number.</exception>
    public static double RequireNumber(JsonElement parent, string name) =>
        Find(parent, name) is { } value
            ? NumberOf(value, name)
            : throw new UpstreamAnswerException($"the answer has no \"{name}\"");

    /// <param name="name">Names the value in an error message.</param>
    public static double NumberOf(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Number && value.GetDouble() is var number && double.IsFinite(number)
            ? number
            : throw new UpstreamAnswerException($"the answer has an invalid \"{name}\"");
}
