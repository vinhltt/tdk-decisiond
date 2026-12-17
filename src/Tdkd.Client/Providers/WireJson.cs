using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Tdkd.Client.Providers;

/// <summary>JSON reading and writing shared by the wire formats.</summary>
internal static class WireJson
{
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
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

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
