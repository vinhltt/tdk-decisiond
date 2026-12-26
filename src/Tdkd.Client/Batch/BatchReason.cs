using Tdkd.Client.Fallback;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Batch;

/// <summary>
/// Why a question of a batch got no answer, as printed in <c>reason</c>. The set is closed: it has these words, some of
/// <see cref="FallbackReason"/> and some of <see cref="BrokerErrorCodes"/>. A published word never changes meaning.
/// </summary>
internal static class BatchReason
{
    public const string Refused = "refused";
    public const string NotSent = "not_sent";
    public const string OutOfTime = "out_of_time";
    public const string BrokerLocked = "broker_locked";
    public const string BrokerUnusable = "broker_unusable";
    public const string ProfileInvalid = "profile_invalid";

    public static string Of(ClientException failure) => failure.Kind == FailureKind.OutOfTime
        ? OutOfTime
        : FallbackRule.Decide(failure).Reason ?? failure switch
    {
        { Kind: FailureKind.Refusal } => Refused,
        { Kind: FailureKind.BrokerError, BrokerCode: { } code } when BrokerErrorCodes.Find(code) is not null => code,
        { ExitCode: ExitCodes.BrokerLocked } => BrokerLocked,
        { ExitCode: ExitCodes.ProtocolMismatch } => BrokerErrorCodes.ProtocolMismatch,
        { ExitCode: ExitCodes.ProfileNotUnlocked } => BrokerErrorCodes.ProfileNotUnlocked,
        { ExitCode: ExitCodes.ProfileInvalid } => ProfileInvalid,
        { ExitCode: ExitCodes.NotAllowed } => FallbackReason.ProviderNotAvailable,
        { Kind: FailureKind.BrokerUnusable } => BrokerUnusable,
        _ => BrokerErrorCodes.InternalError,
    };

    /// <summary>
    /// Whether the other questions would fail in the same way, or somebody has to look at the failure first. A refusal is about
    /// one question, and so is what <see cref="FallbackRule"/> leaves to the next model, apart from a rejected key or account.
    /// </summary>
    public static bool StopsBatch(ClientException failure) =>
        failure.Kind != FailureKind.Refusal
        && (failure.ExitCode == ExitCodes.UpstreamAuthRejected || FallbackRule.Decide(failure).Step != NextStep.AskNext);
}
