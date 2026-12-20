namespace Tdkd.Vault;

public enum VaultError
{
    NotFound,
    AlreadyExists,

    /// <summary>The typed secret or the recovery key does not open the vault.</summary>
    WrongUnlockSecret,

    /// <summary>A file is not a valid age file, was changed, or holds an unknown payload version.</summary>
    Corrupted,

    /// <summary>The vault is older than one this machine has seen.</summary>
    RolledBack,

    /// <summary>Another process changed the vault since it was opened.</summary>
    Conflict,

    /// <summary>A file could not be written, and nothing the user relies on has changed. The operation can be repeated.</summary>
    NotChanged,

    /// <summary>
    /// The change is in force, but a step after it failed. Whoever repeats the operation, or takes it for a failure, does the
    /// wrong thing.
    /// </summary>
    ChangedWithFailure,
}

/// <summary>A vault operation failed. The message is shown to the user, so it never holds a secret or a recipient.</summary>
public sealed class VaultException(VaultError error, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public VaultError Error { get; } = error;
}
