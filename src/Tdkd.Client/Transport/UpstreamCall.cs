using System.Text.Json;
using Tdkd.Contracts;

namespace Tdkd.Client.Transport;

/// <summary>Repeats an upstream call while the upstream is busy, and explains a failure.</summary>
internal static class UpstreamCall
{
    private const int TooManyRequests = 429;
    private const int Overloaded = 529; // Used by TypeSafe.

    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

    // An agent waits for this command, so a longer pause is reported instead of being slept through.
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(30);

    /// <param name="upstream">Binding name for error messages.</param>
    /// <param name="sendAsync">Sends the call once.</param>
    /// <returns>The body of a successful response.</returns>
    /// <exception cref="ClientException">The upstream failed or refused the call.</exception>
    public static async Task<byte[]> SendAsync(
        string upstream,
        Func<CancellationToken, Task<UpstreamResponse>> sendAsync,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var response = await sendAsync(cancellationToken);
            if (response.Status is >= 200 and < 300)
            {
                return response.Body;
            }

            var asked = response.RetryAfter ?? TimeSpan.Zero;
            if (response.Status is not (TooManyRequests or Overloaded) || attempt == Backoff.Length || asked > LongestPause)
            {
                throw Failure(upstream, response);
            }

            await delay(asked > Backoff[attempt] ? asked : Backoff[attempt], cancellationToken);
        }
    }

    private static ClientException Failure(string upstream, UpstreamResponse response)
    {
        var who = $"{SafeText.OneLine(upstream)} answered with HTTP {response.Status}";
        return response.Status switch
        {
            // These bodies may quote a part of the key, so they are never shown.
            401 => new(ExitCodes.UpstreamAuthRejected,
                $"{who}: it does not accept the key. Ask the user to check the key of this profile"),
            402 => new(ExitCodes.UpstreamAuthRejected,
                $"{who}: the account has no credit left or reached its spending limit. Tell the user"),
            403 => new(ExitCodes.UpstreamAuthRejected,
                $"{who}: the key is missing, invalid or not allowed to do this. Ask the user to check the key of this profile"),

            TooManyRequests => new(ExitCodes.UpstreamFailed,
                $"{who}: it still limits the rate after the last attempt{PauseOf(response)}. Try again later"),
            Overloaded => new(ExitCodes.UpstreamFailed, $"{who}: it is overloaded. Try again later"),

            >= 400 and < 500 => new(ExitCodes.UpstreamRequestRejected,
                $"{who}: it rejected the request, and the same request would fail again{ReasonOf(response.Body)}"),
            >= 500 => new(ExitCodes.UpstreamFailed, $"{who}: it failed. Try again later"),
            _ => new(ExitCodes.UpstreamFailed, $"{who}, which is not an answer"),
        };
    }

    private static string PauseOf(UpstreamResponse response) =>
        response.RetryAfter is { } pause && pause > TimeSpan.Zero
            ? $" and asks for a pause of {Math.Ceiling(pause.TotalSeconds)} seconds"
            : "";

    /// <summary>Finds the explanation in the error shapes that the providers document.</summary>
    private static string ReasonOf(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return TextIn(document.RootElement) is { } reason ? $": {SafeText.OneLine(reason)}" : "";
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return "";
        }
    }

    private static string? TextIn(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Array => value.EnumerateArray().Select(TextIn).FirstOrDefault(text => text is not null),
        JsonValueKind.Object => new[] { "error", "errors", "detail", "message", "msg" }
            .Select(name => value.TryGetProperty(name, out var inner) ? TextIn(inner) : null)
            .FirstOrDefault(text => text is not null),
        _ => null,
    };
}
