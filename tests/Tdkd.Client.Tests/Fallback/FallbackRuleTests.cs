using Tdkd.Client.Fallback;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Tests.Fallback;

public class FallbackRuleTests
{
    private static readonly Dictionary<string, (NextStep Step, string? Reason)> OnBrokerCode = new()
    {
        [BrokerErrorCodes.BudgetExhausted] = (NextStep.AskNextProvider, "budget"),
        [BrokerErrorCodes.UpstreamTimeout] = (NextStep.AskNext, "timeout"),
        [BrokerErrorCodes.UpstreamUnreachable] = (NextStep.AskNext, "unreachable"),
        [BrokerErrorCodes.UpstreamResponseTooLarge] = (NextStep.AskNext, "unusable_answer"),
        [BrokerErrorCodes.ModelNotAllowed] = (NextStep.Skip, "model_not_allowed"),
        [BrokerErrorCodes.BindingNotFound] = (NextStep.Skip, "provider_not_available"),
        [BrokerErrorCodes.RouteNotAllowed] = (NextStep.Skip, "provider_not_available"),
        [BrokerErrorCodes.UpstreamTlsFailed] = (NextStep.Stop, null),
        [BrokerErrorCodes.UpstreamResponseWithheld] = (NextStep.Stop, null),
        [BrokerErrorCodes.RequestTooLarge] = (NextStep.Stop, null),
        [BrokerErrorCodes.InvalidRequest] = (NextStep.Stop, null),
        [BrokerErrorCodes.ProfileNotUnlocked] = (NextStep.Stop, null),
        [BrokerErrorCodes.ProfileNotFound] = (NextStep.Stop, null),
        [BrokerErrorCodes.ProtocolMismatch] = (NextStep.Stop, null),
        [BrokerErrorCodes.LockNotAllowed] = (NextStep.Stop, null),
        [BrokerErrorCodes.InternalError] = (NextStep.Stop, null),
        ["sample_code_of_a_newer_broker"] = (NextStep.Stop, null),
    };

    private static readonly Dictionary<FailureKind, (NextStep Step, string? Reason)> OnKind = new()
    {
        [FailureKind.Command] = (NextStep.Stop, null),
        [FailureKind.BrokerUnusable] = (NextStep.Stop, null),
        [FailureKind.BrokerError] = (NextStep.Stop, null), // Without a code.
        [FailureKind.Refusal] = (NextStep.Stop, null),
        [FailureKind.AccountLimit] = (NextStep.AskNextProvider, "account_limit"),
        [FailureKind.UnusableAnswer] = (NextStep.AskNext, "unusable_answer"),
        [FailureKind.UpstreamStatus] = (NextStep.AskNext, "upstream_failed"), // Without a known status.
        [FailureKind.OutOfTime] = (NextStep.AskNext, "timeout"),
        [FailureKind.EndpointTimeout] = (NextStep.AskNext, "timeout"),
        [FailureKind.EndpointUnreachable] = (NextStep.AskNext, "unreachable"),
        [FailureKind.StateTooLong] = (NextStep.Skip, "state_too_long"),
        [FailureKind.ProviderNotAvailable] = (NextStep.Skip, "provider_not_available"),
        [FailureKind.ModelNotAllowed] = (NextStep.Skip, "model_not_allowed"),
        [FailureKind.ProviderFailedBefore] = (NextStep.Skip, "same_provider"),
        [FailureKind.Duplicate] = (NextStep.Skip, "duplicate"),
    };

    public static TheoryData<string> BrokerCodes =>
        [.. BrokerErrorCodes.All.Select(info => info.Code), "sample_code_of_a_newer_broker"];

    public static TheoryData<int> Kinds => [.. Enum.GetValues<FailureKind>().Select(kind => (int)kind)];

    [Theory]
    [MemberData(nameof(BrokerCodes))]
    public void Every_error_code_of_the_broker_has_a_decision(string code) =>
        AssertDecision(OnBrokerCode[code], new ClientException(1, "sample") { Kind = FailureKind.BrokerError, BrokerCode = code });

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_kind_of_failure_has_a_decision(int kind) =>
        AssertDecision(OnKind[(FailureKind)kind], new ClientException(1, "sample") { Kind = (FailureKind)kind });

    [Theory]
    [InlineData(401, nameof(NextStep.AskNextProvider), "unauthorized")]
    [InlineData(402, nameof(NextStep.AskNextProvider), "account_limit")]
    [InlineData(403, nameof(NextStep.AskNext), "forbidden")]
    [InlineData(429, nameof(NextStep.AskNext), "rate_limited")]
    [InlineData(529, nameof(NextStep.AskNext), "overloaded")]
    [InlineData(408, nameof(NextStep.AskNext), "upstream_failed")]
    [InlineData(409, nameof(NextStep.AskNext), "upstream_failed")]
    [InlineData(500, nameof(NextStep.AskNext), "upstream_failed")]
    [InlineData(504, nameof(NextStep.AskNext), "upstream_failed")]
    [InlineData(400, nameof(NextStep.AskNext), "request_rejected")]
    [InlineData(404, nameof(NextStep.AskNext), "request_rejected")]
    [InlineData(413, nameof(NextStep.AskNext), "request_rejected")]
    [InlineData(422, nameof(NextStep.AskNext), "request_rejected")]
    [InlineData(302, nameof(NextStep.AskNext), "upstream_failed")]
    public void A_status_decides_when_nothing_else_does(int status, string step, string reason) => AssertDecision(
        (Enum.Parse<NextStep>(step), reason),
        new ClientException(1, "sample") { Kind = FailureKind.UpstreamStatus, Status = status });

    [Theory]
    [InlineData(200)]
    [InlineData(403)]
    [InlineData(429)]
    public void What_the_adapter_found_counts_before_the_status(int status)
    {
        AssertDecision(
            (NextStep.AskNextProvider, "account_limit"),
            new ClientException(1, "sample") { Kind = FailureKind.AccountLimit, Status = status });
        AssertDecision((NextStep.Stop, null), new ClientException(1, "sample") { Kind = FailureKind.Refusal, Status = status });
    }

    private static void AssertDecision((NextStep Step, string? Reason) expected, ClientException failure)
    {
        var (step, reason) = FallbackRule.Decide(failure);

        Assert.Equal(expected, (step, reason));
    }
}
