using System.Runtime;
using System.Security.Cryptography;
using Tdkd.Vault.Age;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;

namespace Tdkd.Vault;

/// <summary>What opened a vault. It decides how the main identity can be stored again.</summary>
internal enum UnlockKind
{
    /// <summary>The passphrase that wraps the main identity in <c>identity.age</c>.</summary>
    Passphrase,

    /// <summary>The main identity itself; its owner wraps it somewhere else.</summary>
    Identity,

    /// <summary>The recovery key. The main identity is not known.</summary>
    Recovery,
}

/// <summary>An open vault, for use by one thread at a time.</summary>
/// <remarks>
/// A session remembers the hash of <c>vault.age</c>. Under the lock it compares that with the file on disk, so it never
/// replaces or judges a vault that another process wrote in the meantime.
/// </remarks>
internal sealed class VaultSession : IVaultSession
{
    private readonly VaultFiles _files;
    private readonly int _workFactor;
    private readonly UnlockKind _kind;

    /// <summary>Every payload this session ever held. They can share keys, so all of them are zeroed only at the end.</summary>
    private readonly HashSet<VaultPayload> _ownedPayloads;

    private VaultPayload _payload;
    private long _generation;
    private byte[] _vaultFileHash;
    private AgeIdentity? _identity;
    private bool _isDisposed;

    /// <param name="identity">The session keeps a copy, unless it is the recovery key.</param>
    /// <param name="vaultFile">Content of <c>vault.age</c>, or nothing for a vault that is not written yet.</param>
    public VaultSession(
        VaultFiles files, int workFactor, UnlockKind kind, AgeIdentity identity, VaultPayload payload, ReadOnlySpan<byte> vaultFile)
    {
        _files = files;
        _workFactor = workFactor;
        _kind = kind;
        _ownedPayloads = [payload];
        _payload = payload;
        _generation = payload.Generation;
        _vaultFileHash = SHA256.HashData(vaultFile);
        _identity = kind == UnlockKind.Recovery ? null : identity.Copy();
    }

    public VaultPayload Payload
    {
        get
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return _payload;
        }
    }

    /// <summary>Encrypts the main identity for <c>identity.age</c>. This takes as long as an unlock.</summary>
    public static byte[] WrapIdentity(AgeIdentity identity, ReadOnlySpan<byte> passphrase, int workFactor)
    {
        if (passphrase.IsEmpty)
        {
            throw new ArgumentException("The passphrase is empty", nameof(passphrase));
        }

        var text = identity.ToText();
        try
        {
            return AgeFile.EncryptWithPassphrase(text, passphrase, workFactor);
        }
        finally
        {
            SecretBytes.Zero(text);
        }
    }

    public void Save(VaultPayload payload)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (_identity is null)
        {
            throw new InvalidOperationException("A vault opened with the recovery key needs a new passphrase before it can be saved");
        }

        using (_files.Lock())
        {
            ThrowIfChangedOrRolledBack();
            WriteVault(payload, _generation + 1, _identity.Recipient());
            _files.WriteHighestGeneration(_generation);
        }
    }

    public void ChangePassphrase(ReadOnlySpan<byte> newPassphrase)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (_kind == UnlockKind.Identity)
        {
            throw new InvalidOperationException("No passphrase protects the identity of this vault");
        }

        using var newIdentity = AgeIdentity.Generate();
        var wrappedIdentity = WrapIdentity(newIdentity, newPassphrase, _workFactor);
        using (_files.Lock())
        {
            ThrowIfChangedOrRolledBack();

            // Two files cannot be replaced in one step. So the vault first accepts both identities; then whichever
            // identity.age an interruption leaves behind opens it. Only the last step shuts out the old identity.
            var generation = _generation + 1;
            byte[][] both = _identity is null
                ? [newIdentity.Recipient()]
                : [newIdentity.Recipient(), _identity.Recipient()];
            WriteVault(_payload, generation, both);
            _files.Replace(_files.IdentityFile, wrappedIdentity);
            _identity?.Dispose();
            _identity = newIdentity.Copy();
            WriteVault(_payload, generation, newIdentity.Recipient());
            _files.WriteHighestGeneration(_generation);
        }
    }

    public RollbackCheck CheckRollback()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        using (_files.Lock())
        {
            ThrowIfChanged();
            var check = new RollbackCheck(_generation, _files.ReadHighestGeneration());
            if (check.Generation > check.HighestSeen)
            {
                _files.WriteHighestGeneration(check.Generation);
            }

            return check;
        }
    }

    public void AcceptRollback()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        using (_files.Lock())
        {
            ThrowIfChanged();
            _files.WriteHighestGeneration(_generation);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _identity?.Dispose();
        foreach (var payload in _ownedPayloads)
        {
            payload.Dispose();
        }

        RemoveLibraryCopies();
    }

    /// <summary>
    /// BouncyCastle copies the identity into an array of its own for every key agreement. Nobody can wipe that array, but an
    /// aggressive collection returns its memory to the system, which matters for a daemon that runs for days.
    /// </summary>
    private static void RemoveLibraryCopies()
    {
        // A caller that rules out collections for a while would lose that promise.
        if (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    /// <summary>Writes a vault that does not exist yet. The caller holds the lock and records the generation.</summary>
    internal void WriteFirstGeneration() => WriteVault(_payload, _generation + 1, _identity!.Recipient());

    /// <summary>
    /// Replaces <c>vault.age</c>. The highest generation is recorded only afterwards: the other way round, an interruption
    /// would make the untouched vault look like a rollback.
    /// </summary>
    private void WriteVault(VaultPayload payload, long generation, params byte[][] mainRecipients)
    {
        // Only a new vault chooses its recovery key. A payload with another one comes from a different vault, and saving it
        // would turn the recovery key the user wrote down into a useless one.
        if (!payload.RecoveryRecipient.AsSpan().SequenceEqual(_payload.RecoveryRecipient))
        {
            throw new ArgumentException("The payload does not have the recovery recipient of this vault", nameof(payload));
        }

        byte[][] recipients = payload.RecoveryRecipient is { } recovery ? [.. mainRecipients, recovery] : mainRecipients;
        using var content = new SecretBufferWriter();
        VaultPayloadWriter.Write(payload, generation, content);
        var file = AgeFile.Encrypt(content.Written, recipients);
        if (file.Length > VaultFiles.MaxFileLength)
        {
            throw new ArgumentException("The payload is too large for a vault", nameof(payload));
        }

        _files.Replace(_files.VaultFile, file);
        _vaultFileHash = SHA256.HashData(file);
        _generation = generation;
        _payload = payload;
        _payload.Generation = generation;
        _ownedPayloads.Add(payload);
    }

    private void ThrowIfChangedOrRolledBack()
    {
        ThrowIfChanged();
        if (_generation < _files.ReadHighestGeneration())
        {
            throw new VaultException(
                VaultError.RolledBack, "The vault is older than one this machine has seen; accept the rollback first");
        }
    }

    private void ThrowIfChanged()
    {
        var current = _files.Read(_files.VaultFile);
        if (current is null || !SHA256.HashData(current).AsSpan().SequenceEqual(_vaultFileHash))
        {
            throw new VaultException(VaultError.Conflict, "Another process changed the vault; run the command again");
        }
    }
}
