namespace Tdkd.Broker.Update;

/// <summary>An update stops with a message for the user and an exit code of its own.</summary>
internal sealed class UpdateException(int exitCode, string message, Exception? cause = null) : Exception(message, cause)
{
    public int ExitCode { get; } = exitCode;
}
