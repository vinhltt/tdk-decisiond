namespace Tdkd.Client;

/// <summary>A command cannot finish. The message says what happened and, when someone has to act, who does what.</summary>
internal class ClientException(int exitCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public int ExitCode { get; } = exitCode;
}
