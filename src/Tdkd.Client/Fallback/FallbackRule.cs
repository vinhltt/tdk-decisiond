using Tdkd.Client.Transport;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Fallback;

internal enum NextStep
{
    /// <summary>No other model may be asked: it would fail as well, or somebody has to look at this failure first.</summary>
    Stop,

    /// <summary>The model was asked and gave no judgment, so the next one is.</summary>
    AskNext,

    /// <summary>Like <see cref="AskNext"/>, but the failure is one of the whole account, so the provider is not asked again.</summary>
    AskNextProvider,

    /// <summary>The model was not asked, because it is known that it cannot answer.</summary>
    Skip,
}

/// <param name="Reason">One of <see cref="FallbackReason"/>; null when the list stops.</param>
internal readonly record struct FallbackDecision(NextStep Step, string? Reason);

/// <summary>Decides after a failure what happens to the rest of a list of models.</summary>
internal static class FallbackRule
{
    private static readonly FallbackDecision Stop = new(NextStep.Stop, null);

    /// <summary>
    /// The error code of the broker counts first, then what the adapter found in the answer, and then the HTTP status. What is
    /// not known here stops the list, because going on could send the content to more providers for nothing.
    /// </summary>
    public static FallbackDecision Decide(ClientException failure) => failure.Kind switch
    {
        FailureKind.BrokerError => OnBrokerCode(failure.BrokerCode),
        FailureKind.AccountLimit => new(NextStep.AskNextProvider, FallbackReason.AccountLimit),
        FailureKind.UnusableAnswer => new(NextStep.AskNext, FallbackReason.UnusableAnswer),
        FailureKind.UpstreamStatus => OnStatus(failure.Status),
        FailureKind.OutOfTime => new(NextStep.AskNext, FallbackReason.Timeout),
        FailureKind.EndpointTimeout => new(NextStep.AskNext, FallbackReason.Timeout),
        FailureKind.EndpointUnreachable => new(NextStep.AskNext, FallbackReason.Unreachable),
        FailureKind.StateTooLong => new(NextStep.Skip, FallbackReason.StateTooLong),
        FailureKind.ProviderNotAvailable => new(NextStep.Skip, FallbackReason.ProviderNotAvailable),
        FailureKind.ModelNotAllowed => new(NextStep.Skip, FallbackReason.ModelNotAllowed),
        FailureKind.ProviderFailedBefore => new(NextStep.Skip, FallbackReason.SameProvider),
        FailureKind.Duplicate => new(NextStep.Skip, FallbackReason.Duplicate),
        FailureKind.Command or FailureKind.BrokerUnusable or FailureKind.Refusal => Stop,
        _ => Stop,
    };

    private static FallbackDecision OnBrokerCode(string? code) => code switch
    {
        BrokerErrorCodes.BudgetExhausted => new(NextStep.AskNextProvider, FallbackReason.Budget),
        BrokerErrorCodes.UpstreamTimeout => new(NextStep.AskNext, FallbackReason.Timeout),
        BrokerErrorCodes.UpstreamUnreachable => new(NextStep.AskNext, FallbackReason.Unreachable),
        BrokerErrorCodes.UpstreamResponseTooLarge => new(NextStep.AskNext, FallbackReason.UnusableAnswer),
        BrokerErrorCodes.ModelNotAllowed => new(NextStep.Skip, FallbackReason.ModelNotAllowed),
        BrokerErrorCodes.BindingNotFound or BrokerErrorCodes.RouteNotAllowed =>
            new(NextStep.Skip, FallbackReason.ProviderNotAvailable),

        // Among them a certificate that is not valid and an answer that holds the key: signs of an attack that a success of
        // the next model would hide.
        _ => Stop,
    };

    private static FallbackDecision OnStatus(int? status) => status switch
    {
        UpstreamStatus.Unauthorized => new(NextStep.AskNextProvider, FallbackReason.Unauthorized),
        UpstreamStatus.PaymentRequired => new(NextStep.AskNextProvider, FallbackReason.AccountLimit),
        UpstreamStatus.Forbidden => new(NextStep.AskNext, FallbackReason.Forbidden),
        UpstreamStatus.TooManyRequests => new(NextStep.AskNext, FallbackReason.RateLimited),
        UpstreamStatus.Overloaded => new(NextStep.AskNext, FallbackReason.Overloaded),
        UpstreamStatus.RequestTimeout or UpstreamStatus.Conflict => new(NextStep.AskNext, FallbackReason.UpstreamFailed),
        >= 400 and < 500 => new(NextStep.AskNext, FallbackReason.RequestRejected),
        _ => new(NextStep.AskNext, FallbackReason.UpstreamFailed),
    };
}
