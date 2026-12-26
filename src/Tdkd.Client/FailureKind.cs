namespace Tdkd.Client;

/// <summary>What went wrong, as far as it decides whether another model may be asked.</summary>
internal enum FailureKind
{
    /// <summary>Nothing about one model: the call, the settings or this program. Another model would fail as well.</summary>
    Command,

    /// <summary>No broker answers, or the program that does speaks another protocol.</summary>
    BrokerUnusable,

    /// <summary>The broker itself refused or ended the call; <see cref="ClientException.BrokerCode"/> says why.</summary>
    BrokerError,

    /// <summary>The provider answered with an error that only <see cref="ClientException.Status"/> explains.</summary>
    UpstreamStatus,

    /// <summary>The account has no credit left or used up a quota, whatever the status is.</summary>
    AccountLimit,

    /// <summary>The model, or a content filter in front of it, declined the request.</summary>
    Refusal,

    /// <summary>The provider answered, but not with a judgment that can be trusted.</summary>
    UnusableAnswer,

    /// <summary>The model would read only a part of the state, so nothing was sent.</summary>
    StateTooLong,

    /// <summary>The profile has no such provider, or this version of the program does not support it.</summary>
    ProviderNotAvailable,

    /// <summary>The user did not allow the model, or this version of the program cannot use it.</summary>
    ModelNotAllowed,

    /// <summary>An earlier entry of the same list showed that this provider cannot answer now.</summary>
    ProviderFailedBefore,

    /// <summary>An earlier entry of the same list has the same provider and model.</summary>
    Duplicate,

    /// <summary>A local endpoint, which is called without the broker, took too long. It may have worked on the question.</summary>
    EndpointTimeout,

    /// <summary>A local endpoint does not run or broke off the connection.</summary>
    EndpointUnreachable,

    /// <summary>The command has run for so long that it sends nothing any more.</summary>
    OutOfTime,
}
