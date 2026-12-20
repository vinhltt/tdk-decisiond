using System.Text.Json;
using Tdkd.Client.Decisions;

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
    /// Reads the error codes that the provider documents. It never guesses from the free text of a message, because that text
    /// changes and may quote the request.
    /// </summary>
    /// <param name="response">The body of a failed upstream response, which can be any JSON value.</param>
    UpstreamError ReadError(JsonElement response);
}

/// <param name="Body">JSON that the broker forwards unchanged; empty for a GET.</param>
internal sealed record UpstreamRequest(string Method, string Path, ReadOnlyMemory<byte> Body);

/// <param name="Provider">Binding name: a built-in provider or a declared endpoint.</param>
internal sealed record AnswerSource(string Provider, string Profile);

/// <summary>The upstream call succeeded but brought no usable answer. Reported as an upstream failure.</summary>
internal sealed class UpstreamAnswerException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// The model, or the provider's content filter, declined to answer. It is not an upstream failure, and it says nothing about
/// the question: a caller must never read it as a no.
/// </summary>
internal sealed class ModelRefusedException(string message) : Exception(message);
