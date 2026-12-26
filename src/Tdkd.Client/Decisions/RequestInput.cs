using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Tdkd.Contracts;

namespace Tdkd.Client.Decisions;

/// <summary>Reads what the caller wants judged, from a file or from standard input.</summary>
internal static class RequestInput
{
    // Far beyond the context window of every supported model; it only stops a wrong path from filling the memory.
    private const int MaxBytes = 10 * 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <exception cref="ClientException">The file cannot be read, is too large or is not UTF-8 text.</exception>
    public static string ReadFile(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return ReadText(file, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            throw Unreadable($"cannot read {SafeText.OneLine(path)}", exception);
        }
    }

    /// <param name="path">Null reads standard input.</param>
    /// <exception cref="ClientException">The same.</exception>
    public static string ReadFileOrInput(ClientContext context, string? path)
    {
        if (path is not null)
        {
            return ReadFile(path);
        }

        using var input = context.OpenStandardInput();
        return ReadText(input, "standard input");
    }

    /// <param name="name">Names the source in an error message.</param>
    public static string ReadText(Stream source, string name)
    {
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = source.Read(buffer)) > 0)
        {
            content.Write(buffer, 0, count);
            if (content.Length > MaxBytes)
            {
                throw Unreadable($"{SafeText.OneLine(name)} is larger than {MaxBytes / (1024 * 1024)} MiB");
            }
        }

        var bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
        try
        {
            // Some editors and PowerShell start a UTF-8 file with a byte order mark.
            return StrictUtf8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw Unreadable($"{SafeText.OneLine(name)} is not UTF-8 text", exception);
        }
    }

    /// <summary>Parses the request JSON of <c>decide</c>.</summary>
    public static DecisionRequest ParseRequest(string json) => Parse(json, DecisionJsonContext.Default.DecisionRequest);

    /// <summary>Parses a request that may have more fields than the one of <c>decide</c>.</summary>
    public static TRequest Parse<TRequest>(string json, JsonTypeInfo<TRequest> type)
        where TRequest : DecisionRequest
    {
        try
        {
            return JsonSerializer.Deserialize(json, type)
                ?? throw Unreadable("the request is invalid: it must be a JSON object");
        }
        catch (JsonException exception)
        {
            throw Unreadable($"the request is invalid: {SafeText.OneLine(exception.Message)}", exception);
        }
    }

    /// <summary>Wraps plain text as the JSON string that a request carries as its state.</summary>
    public static JsonElement TextState(string text) =>
        JsonSerializer.SerializeToElement(text, DecisionJsonContext.Default.String);

    private static ClientException Unreadable(string problem, Exception? cause = null) =>
        new(ExitCodes.InvalidUsage, problem, cause);
}
