using System.Text.Json;
using Tdkd.Client.Decisions;
using Tdkd.Contracts;

namespace Tdkd.Client.Providers;

/// <summary>
/// Translates between the common decision types and one provider's wire format. An adapter is a pure function: it does no I/O
/// and knows neither keys nor origins.
/// </summary>
internal interface IProviderAdapter
{
    /// <summary>Builds the upstream call. The path must equal a route the broker lists, placeholder included.</summary>
    UpstreamRequest BuildRequest(DecisionRequest request);

    /// <summary>Reads the body of a successful upstream response.</summary>
    /// <param name="request">The request that produced the response.</param>
    /// <param name="source">Who answered, copied into the result.</param>
    /// <param name="body">The upstream response body.</param>
    /// <exception cref="UpstreamAnswerException">The body does not have the provider's documented shape.</exception>
    /// <exception cref="ModelRefusedException">The model declined to answer.</exception>
    DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body);

    /// <summary>
    /// Tells the kind of an error from the codes that the provider documents. It never guesses from the free text of a message,
    /// because that text changes and may quote the request.
    /// </summary>
    /// <param name="response">The body of a failed upstream response, which can be any JSON value.</param>
    UpstreamErrorKind ReadError(JsonElement response);

    /// <summary>
    /// The full id of a model, which the lists of allowed models use, or null when this version cannot use the model with this
    /// provider.
    /// </summary>
    /// <param name="model">The id as a person wrote it. Some providers accept a short form as well.</param>
    string? FullIdOf(string model) => model;
}

/// <param name="Body">JSON that the broker forwards unchanged; empty for a GET.</param>
internal sealed record UpstreamRequest(string Method, string Path, ReadOnlyMemory<byte> Body);

/// <param name="Provider">Binding name: a built-in provider or a declared endpoint.</param>
internal sealed record AnswerSource(string Provider, string Profile);

/// <summary>The upstream call succeeded but brought no usable answer. Reported as an upstream failure.</summary>
internal sealed class UpstreamAnswerException : ClientException
{
    public UpstreamAnswerException(string problem, Exception? innerException = null)
        : base(ExitCodes.UpstreamFailed, problem, innerException) => Kind = FailureKind.UnusableAnswer;
}

/// <summary>
/// The model, or the provider's content filter, declined to answer. It is not an upstream failure, and it says nothing about
/// the question: a caller must never read it as a no.
/// </summary>
internal sealed class ModelRefusedException : ClientException
{
    public ModelRefusedException(string problem)
        : base(ExitCodes.ModelRefused, problem)
    {
        Kind = FailureKind.Refusal;
        Advice = "There is no judgment, and this is not a no";
    }
}
