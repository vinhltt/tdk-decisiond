using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Terminal;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Vault;

namespace Tdkd.Broker;

/// <summary>Maps the exceptions a command may let escape to an exit code and a message for the user.</summary>
internal static class BrokerFailure
{
    public static (int ExitCode, string Message) Describe(Exception exception) => exception switch
    {
        NoTerminalException => (ExitCodes.NoTerminal, exception.Message),
        ReleaseVerificationException => (ExitCodes.SignatureInvalid, exception.Message),
        VaultException vault => (ExitCodeFor(vault.Error), vault.Message),
        KeySourceException => (ExitCodes.KeySourceRejected, exception.Message),
        UnsafeEnvironmentException => (ExitCodes.UnsafeEnvironment, exception.Message),
        SecretTooLongException => (ExitCodes.InvalidUsage, exception.Message),
        OperationCanceledException => (ExitCodes.InvalidUsage, "Canceled; nothing was changed"),

        // The message of an unexpected exception could quote a header or a payload, so only its type is shown.
        _ => (ExitCodes.InternalError, $"internal error: {exception.GetType().Name}"),
    };

    private static int ExitCodeFor(VaultError error) => error switch
    {
        VaultError.RolledBack => ExitCodes.VaultRollback,
        VaultError.WrongUnlockSecret => ExitCodes.WrongUnlockSecret,
        VaultError.NotFound or VaultError.AlreadyExists => ExitCodes.InvalidUsage,
        _ => ExitCodes.InternalError,
    };
}
