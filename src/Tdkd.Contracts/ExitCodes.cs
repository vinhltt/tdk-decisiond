namespace Tdkd.Contracts;

/// <summary>Which binary can return an exit code.</summary>
[Flags]
public enum ExitCodeUser
{
    Client = 1,
    Broker = 2,
    Both = Client | Broker,
}

/// <summary>One row of the exit code table.</summary>
public sealed record ExitCodeInfo(int Code, string Name, ExitCodeUser UsedBy, string Meaning);

/// <summary>
/// Process exit codes of <c>tdkd</c> and <c>tdkd-broker</c>. Agents branch on these numbers, so a published code never
/// changes meaning and is never reused; new situations get new codes.
/// </summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int InvalidUsage = 2;
    public const int BrokerLocked = 20;
    public const int ProfileNotUnlocked = 21;
    public const int ProfileInvalid = 22;
    public const int BudgetExhausted = 30;
    public const int NotAllowed = 31;
    public const int UpstreamFailed = 40;
    public const int UpstreamAuthRejected = 41;
    public const int UpstreamRequestRejected = 42;
    public const int ModelRefused = 43;
    public const int BatchIncomplete = 44;
    public const int ProtocolMismatch = 50;
    public const int NoTerminal = 60;
    public const int SignatureInvalid = 61;
    public const int VaultRollback = 62;
    public const int WrongUnlockSecret = 63;
    public const int KeySourceRejected = 64;
    public const int UnsafeEnvironment = 65;
    public const int InternalError = 70;

    // 128 and the number of the signal, as a shell reports a program that a signal ended.
    public const int Interrupted = 130;
    public const int Terminated = 143;

    public static IReadOnlyList<ExitCodeInfo> All { get; } =
    [
        new(Success, nameof(Success), ExitCodeUser.Both, "Success"),
        new(InvalidUsage, nameof(InvalidUsage), ExitCodeUser.Both, "Wrong syntax or an invalid request"),
        new(BrokerLocked, nameof(BrokerLocked), ExitCodeUser.Client, "The broker is locked or not running"),
        new(ProfileNotUnlocked, nameof(ProfileNotUnlocked), ExitCodeUser.Client, "The profile is not unlocked, or does not exist"),
        new(ProfileInvalid, nameof(ProfileInvalid), ExitCodeUser.Client,
            "No valid profile is selected, or config.json or .agents/.tdkd.json is invalid"),
        new(BudgetExhausted, nameof(BudgetExhausted), ExitCodeUser.Client, "The daily budget is used up"),
        new(NotAllowed, nameof(NotAllowed), ExitCodeUser.Client, "The route, model or provider is not allowed"),
        new(UpstreamFailed, nameof(UpstreamFailed), ExitCodeUser.Client,
            "The upstream failed or gave no usable answer (5xx, 408, 409, timeout, or still 429 after retries)"),
        new(UpstreamAuthRejected, nameof(UpstreamAuthRejected), ExitCodeUser.Client,
            "The upstream rejected the credentials or the account, so the user has to act (401, 402, 403, or 429 for a used-up credit or quota)"),
        new(UpstreamRequestRejected, nameof(UpstreamRequestRejected), ExitCodeUser.Client,
            "The upstream rejected the request itself (a 4xx that is not listed above); the same request fails again"),
        new(ModelRefused, nameof(ModelRefused), ExitCodeUser.Client,
            "The model or a content filter refused to answer, so there is no judgment"),
        new(BatchIncomplete, nameof(BatchIncomplete), ExitCodeUser.Client,
            "Only some of the questions of a batch were answered"),
        new(ProtocolMismatch, nameof(ProtocolMismatch), ExitCodeUser.Client,
            "The client and the broker speak different protocol versions"),
        new(NoTerminal, nameof(NoTerminal), ExitCodeUser.Broker, "No controlling terminal"),
        new(SignatureInvalid, nameof(SignatureInvalid), ExitCodeUser.Broker, "A signature or checksum is invalid"),
        new(VaultRollback, nameof(VaultRollback), ExitCodeUser.Broker, "The vault was rolled back to an older generation"),
        new(WrongUnlockSecret, nameof(WrongUnlockSecret), ExitCodeUser.Broker, "Wrong passphrase or recovery key"),
        new(KeySourceRejected, nameof(KeySourceRejected), ExitCodeUser.Broker,
            "A key source was rejected (helper hash mismatch, missing environment variable)"),
        new(UnsafeEnvironment, nameof(UnsafeEnvironment), ExitCodeUser.Broker,
            "The environment is unsafe, so the broker refuses to run"),
        new(InternalError, nameof(InternalError), ExitCodeUser.Both, "Internal error"),
        new(Interrupted, nameof(Interrupted), ExitCodeUser.Client, "Stopped by SIGINT, for example with Ctrl+C"),
        new(Terminated, nameof(Terminated), ExitCodeUser.Client, "Stopped by SIGTERM, for example by a time limit"),
    ];
}
