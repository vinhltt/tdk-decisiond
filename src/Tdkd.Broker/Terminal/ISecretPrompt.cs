namespace Tdkd.Broker.Terminal;

/// <summary>Reads secrets from the person at the terminal.</summary>
internal interface ISecretPrompt
{
    /// <summary>
    /// Shows <paramref name="prompt"/> and reads one line without echoing it. Returns the bytes before the line end in a new
    /// buffer, which is empty when the user only pressed Enter. The caller owns the buffer and zeroes it.
    /// </summary>
    /// <exception cref="OperationCanceledException">The user ended the input without a line.</exception>
    /// <exception cref="SecretTooLongException">The line does not fit; nothing of it is returned.</exception>
    byte[] ReadSecret(string prompt);
}

/// <summary>
/// The user's controlling terminal. It is independent of standard input and output, which may be pipes, for example when a
/// secret manager starts the broker.
/// </summary>
internal interface IUserTerminal : ISecretPrompt, IDisposable
{
    /// <summary>Shows <paramref name="prompt"/> and reads one echoed line, for example a confirmation.</summary>
    /// <exception cref="OperationCanceledException">The user ended the input without a line.</exception>
    /// <exception cref="SecretTooLongException">The line does not fit.</exception>
    string ReadLine(string prompt);

    void WriteLine(string text);

    /// <summary>
    /// Shows a generated secret once. It goes only to the terminal, never to standard output, which may be captured.
    /// </summary>
    void WriteSecretLine(ReadOnlySpan<byte> secret);
}

/// <summary>The process has no terminal to ask the user, so a command that needs one refuses to run.</summary>
internal sealed class NoTerminalException() : Exception(
    "This command needs your terminal. Run it yourself in a terminal window; an agent or a background job cannot run it.");

/// <summary>The typed line is longer than a key or passphrase can be.</summary>
internal sealed class SecretTooLongException(int limit) : Exception($"The input is longer than {limit} bytes");
