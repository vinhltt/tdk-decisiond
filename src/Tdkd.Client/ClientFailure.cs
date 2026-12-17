using Tdkd.Client.Providers;
using Tdkd.Contracts;

namespace Tdkd.Client;

/// <summary>Maps the exceptions a command may let escape to an exit code and a message.</summary>
internal static class ClientFailure
{
    public static (int ExitCode, string Message) Describe(Exception exception) => exception switch
    {
        ClientException known => (known.ExitCode, known.Message),
        ModelRefusedException => (
            ExitCodes.ModelRefused, $"{exception.Message}. There is no judgment, and this is not a no"),
        UpstreamAnswerException => (
            ExitCodes.UpstreamFailed, $"the upstream gave no usable answer: {exception.Message}"),
        OperationCanceledException => (ExitCodes.InvalidUsage, "canceled"),
        _ => (ExitCodes.InternalError, $"internal error: {exception.GetType().Name}: {SafeText.OneLine(exception.Message)}"),
    };
}
