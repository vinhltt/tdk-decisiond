using Tdkd.Contracts;

namespace Tdkd.Client;

/// <summary>Maps the exceptions a command may let escape to an exit code and a message.</summary>
internal static class ClientFailure
{
    public static (int ExitCode, string Message) Describe(Exception exception) => exception switch
    {
        ClientException known => (known.ExitCode, known.Message),
        _ => (ExitCodes.InternalError, $"internal error: {exception.GetType().Name}: {SafeText.OneLine(exception.Message)}"),
    };
}
