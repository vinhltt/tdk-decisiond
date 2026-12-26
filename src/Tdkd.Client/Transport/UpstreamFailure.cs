using System.Text;
using System.Text.Json;
using Tdkd.Client.Providers;
using Tdkd.Contracts;

namespace Tdkd.Client.Transport;

/// <summary>
/// Words a failure of a provider. The provider knows the reason and this program does not, so the whole body is shown as it
/// came. The broker has already withheld a body that holds the whole key.
/// </summary>
internal static class UpstreamFailure
{
    private const int MaxBodyLength = 2000;

    private const string LimitReached = "The account has no credit left or reached its limit. Tell the user";

    /// <param name="upstream">Binding name.</param>
    /// <param name="response">A response without a successful status.</param>
    /// <param name="readError">Tells from the body what kind of error it is.</param>
    public static ClientException Of(
        string upstream, UpstreamResponse response, Func<JsonElement, UpstreamErrorKind> readError)
    {
        var error = UpstreamError.In(response, readError);
        var (exitCode, advice) = error.Kind == UpstreamErrorKind.AccountLimit
            ? (ExitCodes.UpstreamAuthRejected, LimitReached)
            : AdviceOn(response);
        return error.Kind == UpstreamErrorKind.Refusal
            ? Refusal(upstream, response, error, "the model or a content filter declined the request")
            : new ClientException(exitCode, Answer(upstream, response, error))
            {
                Kind = error.Kind == UpstreamErrorKind.AccountLimit ? FailureKind.AccountLimit : FailureKind.UpstreamStatus,
                Status = response.Status,
                ProviderCode = error.Code,
                Advice = advice,
            };
    }

    /// <summary>
    /// Adds who answered, and what, to the reason why a response with a successful status brought no judgment. A provider can
    /// still fail after it sent the status, and then the body holds its error.
    /// </summary>
    /// <param name="reason">What the adapter found.</param>
    public static ClientException InSuccess(
        string upstream, UpstreamResponse response, Func<JsonElement, UpstreamErrorKind> readError, ClientException reason)
    {
        var error = UpstreamError.In(response, readError);
        if (reason.Kind == FailureKind.Refusal)
        {
            return Refusal(upstream, response, error, reason.Problem);
        }

        // Without an error in it, the body can hold a judgment that was refused for a good reason, so it is not shown.
        if (!error.IsReported)
        {
            return new UpstreamAnswerException(
                $"{Who(upstream, response, error)} but gave no usable answer: {reason.Problem}", reason)
            {
                Status = response.Status,
            };
        }

        return error.Kind == UpstreamErrorKind.Refusal
            ? Refusal(upstream, response, error, "the model or a content filter declined the request")
            : new UpstreamAnswerException(Answer(upstream, response, error), reason)
            {
                Kind = error.Kind == UpstreamErrorKind.AccountLimit ? FailureKind.AccountLimit : FailureKind.UnusableAnswer,
                Status = response.Status,
                ProviderCode = error.Code,
                Advice = error.Kind == UpstreamErrorKind.AccountLimit
                    ? LimitReached
                    : "The provider failed after it had accepted the request, so there is no usable answer",
            };
    }

    private static ModelRefusedException Refusal(
        string upstream, UpstreamResponse response, UpstreamError error, string problem) =>
        new($"{Answer(upstream, response, error)}; {problem}")
        {
            Status = response.Status,
            ProviderCode = error.Code,
        };

    private static string Answer(string upstream, UpstreamResponse response, UpstreamError error)
    {
        var body = SafeText.OneLine(Encoding.UTF8.GetString(response.Body), MaxBodyLength);
        return $"{Who(upstream, response, error)}{(body.Length == 0 ? " and an empty body" : $": {body}")}";
    }

    private static string Who(string upstream, UpstreamResponse response, UpstreamError error) =>
        $"{SafeText.OneLine(upstream)} answered with HTTP {response.Status}{(error.Code is null ? "" : $" ({error.Code})")}";

    private static (int ExitCode, string Advice) AdviceOn(UpstreamResponse response) => response.Status switch
    {
        UpstreamStatus.Unauthorized => (ExitCodes.UpstreamAuthRejected,
            "The provider does not accept the key. Ask the user to check the key of this profile"),
        UpstreamStatus.PaymentRequired => (ExitCodes.UpstreamAuthRejected, LimitReached),

        // The reason can be the key, the model, the region or a rule of the account, and the status does not tell which.
        UpstreamStatus.Forbidden => (ExitCodes.UpstreamAuthRejected,
            "The provider refuses this key or this model. Ask the user to check in the account at the provider what the key may use"),

        // Not repeated here: the provider may have worked on the request and charged it before it gave up.
        UpstreamStatus.RequestTimeout or UpstreamStatus.Conflict => (ExitCodes.UpstreamFailed,
            "The provider did not finish the request, which may still cost money. Try again later"),

        UpstreamStatus.TooManyRequests => (ExitCodes.UpstreamFailed,
            $"The provider still limits the rate after the last attempt{PauseOf(response)}. Try again later"),
        UpstreamStatus.Overloaded => (ExitCodes.UpstreamFailed, "The provider is overloaded. Try again later"),

        >= 400 and < 500 => (ExitCodes.UpstreamRequestRejected,
            "The provider rejected the request, and the same request would fail again"),
        >= 500 => (ExitCodes.UpstreamFailed, "The provider failed. Try again later"),
        _ => (ExitCodes.UpstreamFailed, "This status is not an answer"),
    };

    private static string PauseOf(UpstreamResponse response) =>
        response.RetryAfter is { } pause && pause > TimeSpan.Zero
            ? $" and asks for a pause of {Math.Ceiling(pause.TotalSeconds)} seconds"
            : "";
}
