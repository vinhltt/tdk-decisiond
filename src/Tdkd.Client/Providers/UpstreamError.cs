using System.Globalization;
using System.Text.Json;
using Tdkd.Client.Transport;

namespace Tdkd.Client.Providers;

/// <summary>What the body of a failed response adds to its HTTP status.</summary>
internal enum UpstreamErrorKind
{
    /// <summary>Nothing: the status says all there is to know.</summary>
    Other,

    /// <summary>The model, or a content filter in front of it, declined the request.</summary>
    Refusal,

    /// <summary>The account has no credit left or used up a quota, so asking again does not help.</summary>
    AccountLimit,
}

/// <param name="Code">The provider's own error code, or null when the body has none.</param>
/// <param name="IsReported">The body has a field for an error, and something in it.</param>
internal sealed record UpstreamError(UpstreamErrorKind Kind, string? Code, bool IsReported)
{
    private static UpstreamError None { get; } = new(UpstreamErrorKind.Other, null, false);

    /// <param name="readError">The part that depends on the provider.</param>
    public static UpstreamError In(UpstreamResponse response, Func<JsonElement, UpstreamErrorKind> readError)
    {
        try
        {
            using var document = JsonDocument.Parse(response.Body);
            var root = document.RootElement;

            // Some providers repeat the status in the place of the code.
            var status = response.Status.ToString(CultureInfo.InvariantCulture);
            var isReported = WireJson.Find(root, "error") is not null || ErrorsIn(root).Any();
            return new UpstreamError(readError(root), CodesIn(root).FirstOrDefault(code => code != status), isReported);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return None;
        }
    }

    /// <summary>
    /// Every code in the places that the providers document, the most exact one first. The names do not collide, so one
    /// order fits all of them.
    /// </summary>
    private static IEnumerable<string> CodesIn(JsonElement response)
    {
        var error = WireJson.Find(response, "error");
        var details = error is { } parent ? WireJson.Find(parent, "metadata") : null;
        return new[]
        {
            CodeIn(details, "limit_source"),
            CodeIn(details, "error_type"),
            CodeIn(error, "code"),
            CodeIn(error, "type"),
        }.Concat(ErrorsIn(response).Select(item => CodeIn(item, "code"))).OfType<string>();
    }

    private static IEnumerable<JsonElement> ErrorsIn(JsonElement response) =>
        WireJson.Find(response, "errors") is { ValueKind: JsonValueKind.Array } errors ? errors.EnumerateArray() : [];

    private static string? CodeIn(JsonElement? parent, string name) =>
        parent is { } known ? WireJson.FindCode(known, name) : null;
}
