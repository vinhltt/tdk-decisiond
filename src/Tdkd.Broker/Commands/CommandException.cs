using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

/// <summary>
/// A user command stops. The message is shown to the user; it says what to do and never repeats an argument that nobody
/// checked yet, because that could be a key pasted into the wrong place.
/// </summary>
internal sealed class CommandException(string message, int exitCode = ExitCodes.InvalidUsage) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}
