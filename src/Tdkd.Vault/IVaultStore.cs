using Tdkd.Vault.Payload;

namespace Tdkd.Vault;

/// <summary>Creates and opens the encrypted vault of one location.</summary>
/// <remarks>
/// <para>
/// The vault is two age files. <c>identity.age</c> holds the main identity, wrapped by the unlock secret the user types.
/// <c>vault.age</c> holds a <see cref="VaultPayload"/>, encrypted to the main identity and, when enabled, to the recovery
/// identity. A service wraps the main identity with an OS facility instead, and uses the members named "WithIdentity".
/// </para>
/// <para>
/// Every secret goes in as a span that the caller owns and zeroes. No member returns, logs or puts into an exception a
/// recipient in plain text: whoever knows one can forge a vault.
/// </para>
/// </remarks>
public interface IVaultStore
{
    bool Exists { get; }

    /// <summary>Creates both files around an empty payload. Whatever makes it fail, neither file is left behind.</summary>
    /// <exception cref="VaultException"><see cref="VaultError.AlreadyExists"/> when either file exists.</exception>
    NewVault Create(ReadOnlySpan<byte> passphrase, bool withRecovery);

    /// <summary>Creates only <c>vault.age</c> and returns the main identity, for a caller that wraps it itself.</summary>
    /// <exception cref="VaultException"><see cref="VaultError.AlreadyExists"/> when the file exists.</exception>
    NewVault CreateWithIdentity(bool withRecovery);

    /// <exception cref="VaultException">
    /// <see cref="VaultError.WrongUnlockSecret"/>, <see cref="VaultError.NotFound"/>, <see cref="VaultError.Corrupted"/>, or
    /// <see cref="VaultError.Conflict"/> when another process keeps the vault locked.
    /// </exception>
    IVaultSession Open(ReadOnlySpan<byte> passphrase);

    /// <summary>
    /// Opens the payload with the recovery identity. The main identity stays unknown, so the only write the session allows
    /// is <see cref="IVaultSession.ChangePassphrase"/>, which creates a new one.
    /// </summary>
    /// <param name="recoveryKey">The <c>AGE-SECRET-KEY-1…</c> text as ASCII bytes.</param>
    /// <exception cref="VaultException">As for <see cref="Open"/>.</exception>
    IVaultSession OpenWithRecovery(ReadOnlySpan<byte> recoveryKey);

    /// <param name="identity">Bytes that <see cref="NewVault.Identity"/> returned.</param>
    /// <exception cref="VaultException">As for <see cref="Open"/>.</exception>
    IVaultSession OpenWithIdentity(ReadOnlySpan<byte> identity);
}

/// <summary>An open vault. Disposing it zeroes the identity and the payload.</summary>
/// <remarks>
/// Opening does not check for a rollback, so that the user can accept one. Every caller except that command calls
/// <see cref="CheckRollback"/> right after opening and stops when it reports a rollback.
/// </remarks>
public interface IVaultSession : IDisposable
{
    /// <summary>The decrypted payload. The session owns it; callers copy the bytes they keep.</summary>
    VaultPayload Payload { get; }

    /// <summary>
    /// Encrypts <paramref name="payload"/> with the next generation number and replaces <c>vault.age</c> atomically.
    /// </summary>
    /// <exception cref="VaultException">
    /// <see cref="VaultError.Conflict"/> when another process saved the vault after this session opened it, or
    /// <see cref="VaultError.RolledBack"/> when the vault is older than one this machine has seen. With
    /// <see cref="VaultError.ChangedWithFailure"/> the vault is saved all the same, and only a step after that failed.
    /// </exception>
    /// <exception cref="IOException">The vault could not be written. It is unchanged.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    /// <exception cref="InvalidOperationException">The session was opened with the recovery key.</exception>
    void Save(VaultPayload payload);

    /// <summary>Creates a new main identity, encrypts the vault to it, and wraps it with the new passphrase.</summary>
    /// <remarks>An old copy of <c>identity.age</c> with the old passphrase cannot open the result.</remarks>
    /// <exception cref="VaultException">
    /// As for <see cref="Save"/>. With <see cref="VaultError.ChangedWithFailure"/> the new passphrase is in force. With
    /// <see cref="VaultError.NotChanged"/> a file could not be written, and what opened the vault still does.
    /// </exception>
    /// <exception cref="InvalidOperationException">The session was opened with the main identity itself.</exception>
    void ChangePassphrase(ReadOnlySpan<byte> newPassphrase);

    /// <summary>Compares the payload's generation with the highest one this machine has seen.</summary>
    /// <exception cref="VaultException"><see cref="VaultError.Conflict"/>, as for <see cref="Save"/>.</exception>
    RollbackCheck CheckRollback();

    /// <summary>Makes the current generation the highest one seen. Call it only after the user confirmed at a terminal.</summary>
    /// <exception cref="VaultException"><see cref="VaultError.Conflict"/>, as for <see cref="Save"/>.</exception>
    void AcceptRollback();
}

/// <summary>Result of <see cref="IVaultSession.CheckRollback"/>.</summary>
public readonly record struct RollbackCheck(long Generation, long HighestSeen)
{
    public bool IsRollback => Generation < HighestSeen;
}

/// <summary>A vault that was just created, with the secrets that are shown or stored exactly once.</summary>
/// <param name="session">The open vault.</param>
/// <param name="recoveryKey">The recovery identity, or null when recovery is off. It is never available again.</param>
/// <param name="identity">The main identity, only from <see cref="IVaultStore.CreateWithIdentity"/>.</param>
public sealed class NewVault(IVaultSession session, byte[]? recoveryKey, byte[]? identity) : IDisposable
{
    public IVaultSession Session { get; } = session;

    public byte[]? RecoveryKey { get; } = recoveryKey;

    public byte[]? Identity { get; } = identity;

    public void Dispose()
    {
        SecretBytes.Zero(RecoveryKey);
        SecretBytes.Zero(Identity);
        Session.Dispose();
    }
}
