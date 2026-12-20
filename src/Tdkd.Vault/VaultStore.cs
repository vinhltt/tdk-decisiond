using Tdkd.Vault.Age;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;

namespace Tdkd.Vault;

/// <summary>The vault in one pair of directories.</summary>
/// <remarks>
/// <c>vault.age</c> and <c>identity.age</c> are ordinary age files, so the <c>age</c> program opens them in an emergency:
/// <c>age -d -i recovery.txt vault.age</c>.
/// </remarks>
public sealed class VaultStore : IVaultStore
{
    /// <summary>
    /// Base-two logarithm of the scrypt cost, the default of the <c>age</c> program: 256 MiB of memory for each guess. It is
    /// also the limit for reading, so that a planted file cannot make an unlock more expensive than a real one.
    /// </summary>
    internal const int WorkFactor = 18;

    /// <summary>Name of the file that holds the encrypted vault, inside the data directory.</summary>
    public const string FileName = "vault.age";

    private readonly VaultFiles _files;
    private readonly int _workFactor;

    /// <param name="dataDirectory">
    /// Holds the encrypted files; see <see cref="Contracts.Configuration.TdkdPaths.DataDirectory"/>.
    /// </param>
    /// <param name="stateDirectory">
    /// Holds the highest generation seen; see <see cref="Contracts.Configuration.TdkdPaths.StateDirectory"/>.
    /// </param>
    public VaultStore(string dataDirectory, string stateDirectory)
        : this(new VaultFiles(dataDirectory, stateDirectory), WorkFactor)
    {
    }

    /// <summary>Lets tests use a cheap key derivation and interrupt a write.</summary>
    internal VaultStore(VaultFiles files, int workFactor)
    {
        _files = files;
        _workFactor = workFactor;
    }

    public bool Exists
    {
        get
        {
            if (File.Exists(_files.VaultFile))
            {
                return true;
            }

            // On Windows the name is missing for a moment while another process replaces the file, so only an answer under
            // the lock counts. Without a lock file there never was a vault, and asking must not create anything.
            if (!File.Exists(_files.LockFile))
            {
                return false;
            }

            using (_files.Lock())
            {
                return File.Exists(_files.VaultFile);
            }
        }
    }

    public NewVault Create(ReadOnlySpan<byte> passphrase, bool withRecovery)
    {
        // Checked again under the lock; this saves the user the wait for the key derivation.
        ThrowIfAnyExists(_files.VaultFile, _files.IdentityFile);
        using var identity = AgeIdentity.Generate();
        var wrappedIdentity = VaultSession.WrapIdentity(identity, passphrase, _workFactor);
        using (_files.Lock())
        {
            ThrowIfAnyExists(_files.VaultFile, _files.IdentityFile);
            return CreateVault(identity, wrappedIdentity, withRecovery);
        }
    }

    public NewVault CreateWithIdentity(bool withRecovery)
    {
        using var identity = AgeIdentity.Generate();
        using (_files.Lock())
        {
            ThrowIfAnyExists(_files.VaultFile);
            return CreateVault(identity, wrappedIdentity: null, withRecovery);
        }
    }

    public IVaultSession Open(ReadOnlySpan<byte> passphrase)
    {
        var (vaultFile, identityFile) = ReadFiles();
        if (identityFile is null)
        {
            throw new VaultException(
                VaultError.NotFound, $"{_files.IdentityFile} is missing; restore it or open the vault with the recovery key");
        }

        using var identity = UnwrapIdentity(identityFile, passphrase);
        return TryOpen(vaultFile, identity, UnlockKind.Passphrase) ?? throw new VaultException(
            VaultError.Corrupted,
            "vault.age and identity.age do not belong together. If 'tdkd-broker recover' was interrupted, run it again: the vault "
            + "still has all its keys. Otherwise, restore both files from the same backup");
    }

    public IVaultSession OpenWithRecovery(ReadOnlySpan<byte> recoveryKey) => OpenWithKey(recoveryKey, UnlockKind.Recovery);

    public IVaultSession OpenWithIdentity(ReadOnlySpan<byte> identity) => OpenWithKey(identity, UnlockKind.Identity);

    /// <summary>The caller holds the lock and checked that there is no vault.</summary>
    /// <param name="wrappedIdentity">Content of <c>identity.age</c>, or null when the caller stores the identity itself.</param>
    private NewVault CreateVault(AgeIdentity identity, byte[]? wrappedIdentity, bool withRecovery)
    {
        // The count goes on from a vault that was here before, so that an old copy of it is still noticed as a rollback.
        // Without a vault, the new number can be recorded first; then a directory that cannot be written is found in time.
        var previousGeneration = _files.ReadHighestGeneration();
        _files.WriteHighestGeneration(previousGeneration + 1);

        using var recovery = withRecovery ? AgeIdentity.Generate() : null;
        var payload = new VaultPayload { Generation = previousGeneration, RecoveryRecipient = recovery?.Recipient() };
        var kind = wrappedIdentity is null ? UnlockKind.Identity : UnlockKind.Passphrase;
        var session = new VaultSession(_files, _workFactor, kind, identity, payload, vaultFile: []);
        try
        {
            // The vault comes last, because it is what makes the location count as in use.
            if (wrappedIdentity is not null)
            {
                _files.Replace(_files.IdentityFile, wrappedIdentity);
            }

            session.WriteFirstGeneration();
            return new NewVault(session, recovery?.ToText(), wrappedIdentity is null ? identity.ToText() : null);
        }
        catch
        {
            session.Dispose();

            // Nobody has seen the recovery key or the identity of this vault, and it is empty. What is left of it would only
            // stand in the way of the next attempt.
            TryDelete(_files.VaultFile);
            if (wrappedIdentity is not null)
            {
                TryDelete(_files.IdentityFile);
            }

            throw;
        }
    }

    /// <summary>For cleaning up after a failure, which is the one to report. A file that stays is named by the next setup.</summary>
    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void ThrowIfAnyExists(string vaultFile, string? identityFile = null)
    {
        if (File.Exists(vaultFile))
        {
            throw new VaultException(VaultError.AlreadyExists, $"There is already a vault: {vaultFile}");
        }

        if (File.Exists(identityFile))
        {
            throw new VaultException(
                VaultError.AlreadyExists,
                $"{identityFile} exists without a vault. Restore vault.age, or delete this file if there never was one.");
        }
    }

    private VaultSession OpenWithKey(ReadOnlySpan<byte> key, UnlockKind kind)
    {
        var (vaultFile, _) = ReadFiles();
        if (!AgeIdentity.TryParse(key, out var identity))
        {
            throw new VaultException(VaultError.WrongUnlockSecret, "This is not a key of the form AGE-SECRET-KEY-1…");
        }

        using (identity)
        {
            return TryOpen(vaultFile, identity, kind)
                ?? throw new VaultException(VaultError.WrongUnlockSecret, "This key does not open the vault");
        }
    }

    /// <summary>Returns null when the vault is not encrypted to the identity.</summary>
    private VaultSession? TryOpen(byte[] vaultFile, AgeIdentity identity, UnlockKind kind)
    {
        byte[] content;
        try
        {
            content = AgeFile.Decrypt(vaultFile, identity);
        }
        catch (AgeException exception)
        {
            return exception.Error == AgeError.NoMatch ? null : throw Damaged(_files.VaultFile, exception);
        }

        try
        {
            return new VaultSession(_files, _workFactor, kind, identity, VaultPayloadReader.Read(content), vaultFile);
        }
        finally
        {
            SecretBytes.Zero(content);
        }
    }

    private AgeIdentity UnwrapIdentity(byte[] identityFile, ReadOnlySpan<byte> passphrase)
    {
        byte[] text;
        try
        {
            text = AgeFile.DecryptWithPassphrase(identityFile, passphrase, maxWorkFactor: WorkFactor);
        }
        catch (AgeException exception)
        {
            throw exception.Error == AgeError.NoMatch
                ? new VaultException(VaultError.WrongUnlockSecret, "The passphrase does not open the vault")
                : Damaged(_files.IdentityFile, exception);
        }

        try
        {
            return AgeIdentity.TryParse(text, out var identity) ? identity : throw Damaged(_files.IdentityFile);
        }
        finally
        {
            SecretBytes.Zero(text);
        }
    }

    /// <summary>Reads both files under the lock, because a change of the passphrase replaces one after the other.</summary>
    private (byte[] VaultFile, byte[]? IdentityFile) ReadFiles()
    {
        if (Exists)
        {
            using (_files.Lock())
            {
                if (_files.Read(_files.VaultFile) is { } vaultFile)
                {
                    return (vaultFile, _files.Read(_files.IdentityFile));
                }
            }
        }

        throw new VaultException(
            VaultError.NotFound, $"There is no vault at {_files.VaultFile}; create one with 'tdkd-broker setup'");
    }

    private static VaultException Damaged(string path, AgeException? exception = null) =>
        new(VaultError.Corrupted, $"{path} is damaged; restore it from a backup", exception);
}
