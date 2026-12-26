using System.Text.Json;
using Tdkd.Client.Providers;
using Tdkd.Contracts;

namespace Tdkd.Client.Transport;

/// <summary>Repeats an upstream call while the upstream is busy.</summary>
internal static class UpstreamCall
{
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

    // An agent waits for this command, so a longer pause is reported instead of being slept through.
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(30);

    /// <param name="upstream">Binding name for error messages.</param>
    /// <param name="sendAsync">Sends the call once.</param>
    /// <param name="readError">Tells from the body of a failed response what kind of error it is.</param>
    /// <param name="window">No attempt starts after its end.</param>
    /// <returns>A successful response.</returns>
    /// <exception cref="ClientException">The upstream failed or refused the call, or it is too late to send one.</exception>
    /// <exception cref="ModelRefusedException">The model or a content filter declined the request.</exception>
    public static async Task<UpstreamResponse> SendAsync(
        string upstream,
        Func<CancellationToken, Task<UpstreamResponse>> sendAsync,
        Func<JsonElement, UpstreamErrorKind> readError,
        SendWindow window,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        if (!window.IsOpen)
        {
            throw new ClientException(
                ExitCodes.UpstreamFailed,
                $"the command has run for more than {SendWindow.Length.TotalSeconds} seconds, so it sends no request any more")
            {
                Kind = FailureKind.OutOfTime,
            };
        }

        for (var attempt = 0; ; attempt++)
        {
            var response = await sendAsync(cancellationToken);
            if (response.Status is >= 200 and < 300)
            {
                return response;
            }

            var failure = UpstreamFailure.Of(upstream, response, readError);
            var mayPass = IsBusy(failure);
            var asked = response.RetryAfter ?? TimeSpan.Zero;
            if (!mayPass || attempt == Backoff.Length || asked > LongestPause)
            {
                throw failure;
            }

            var pause = asked > Backoff[attempt] ? asked : Backoff[attempt];
            if (!window.IsOpenAfter(pause))
            {
                throw failure;
            }

            await delay(pause, cancellationToken);

            // A pause can last longer than it was meant to.
            if (!window.IsOpen)
            {
                throw failure;
            }
        }
    }

    /// <summary>
    /// Whether the upstream only asks for some patience. An account without credit or quota can have the same status, but waiting
    /// does not help it.
    /// </summary>
    public static bool IsBusy(ClientException failure) => failure is
    {
        Kind: FailureKind.UpstreamStatus,
        Status: UpstreamStatus.TooManyRequests or UpstreamStatus.Overloaded,
    };
}
