namespace Tdkd.Client;

/// <summary>
/// A command cannot finish. The message says what happened and, when someone has to act, who does what. The other properties
/// say the same to the program, which never reads the message to decide something.
/// </summary>
/// <param name="problem">What happened, without a full stop.</param>
internal class ClientException(int exitCode, string problem, Exception? innerException = null)
    : Exception(problem, innerException)
{
    public int ExitCode { get; } = exitCode;

    public FailureKind Kind { get; init; }

    /// <summary>HTTP status of the provider; null when the provider sent none.</summary>
    public int? Status { get; init; }

    /// <summary>The provider's own error code; null when it sent none.</summary>
    public string? ProviderCode { get; init; }

    /// <summary>Error code of the broker; null when the failure does not come from it.</summary>
    public string? BrokerCode { get; init; }

    /// <summary>What to do about it. Left out where the program goes on by itself.</summary>
    public string? Advice { get; init; }

    public string Problem => base.Message;

    public override string Message => Advice is null ? Problem : $"{Problem}. {Advice}";
}
