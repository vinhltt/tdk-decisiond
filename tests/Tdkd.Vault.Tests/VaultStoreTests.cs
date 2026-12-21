using System.Text;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;
using static Tdkd.Vault.Tests.VaultSandbox;

namespace Tdkd.Vault.Tests;

public sealed class VaultStoreTests : IDisposable
{
    private readonly VaultSandbox _sandbox = new();

    private VaultStore Store => _sandbox.Store;

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void The_passphrase_opens_what_was_saved()
    {
        var key = SentinelKey.Create();
        Assert.False(Store.Exists);

        _sandbox.CreateVault(key);

        Assert.True(Store.Exists);
        using var session = Store.Open(Passphrase);
        var stored = Assert.IsType<StoredKey>(session.Payload.FindProfile("sample-dev")?.FindBinding("openrouter")?.Key);
        Assert.True(stored.Matches(key.Bytes));
        Assert.Equal(2, session.Payload.Generation);
    }

    [Fact]
    public void The_product_uses_the_work_factor_of_the_age_program()
    {
        var store = new VaultStore(_sandbox.DataDirectory, _sandbox.StateDirectory);

        store.Create(Passphrase, withRecovery: false).Dispose();

        Assert.EndsWith(" 18", File.ReadLines(_sandbox.Files.IdentityFile).ElementAt(1));
        store.Open(Passphrase).Dispose();
    }

    [Fact]
    public void A_wrong_passphrase_opens_nothing()
    {
        _sandbox.CreateVault();

        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.Open(OtherPassphrase));
        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.Open([]));
    }

    [Fact]
    public void An_empty_passphrase_cannot_protect_a_vault()
    {
        Assert.Throws<ArgumentException>(() => Store.Create([], withRecovery: false));

        Assert.False(Store.Exists);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_setup_that_fails_can_be_repeated(int interruptedWrite)
    {
        var failing = new VaultStore(
            new InterruptedFiles(_sandbox.DataDirectory, _sandbox.StateDirectory, interruptedWrite), LowWorkFactor);

        Assert.Throws<PowerLossException>(() => failing.Create(Passphrase, withRecovery: true));

        Assert.False(Store.Exists);
        using var vault = Store.Create(Passphrase, withRecovery: true);
        Assert.False(vault.Session.CheckRollback().IsRollback);
        Store.OpenWithRecovery(vault.RecoveryKey).Dispose();
    }

    [Fact]
    public void A_damaged_record_of_the_generation_stops_a_setup_before_it_writes()
    {
        Directory.CreateDirectory(_sandbox.StateDirectory);
        File.WriteAllText(_sandbox.Files.GenerationFile, "sample");

        VaultAssert.Fails(VaultError.Corrupted, () => Store.Create(Passphrase, withRecovery: true));

        Assert.False(File.Exists(_sandbox.Files.IdentityFile));
        Assert.False(Store.Exists);
    }

    [Fact]
    public void Nothing_to_open_is_reported_as_such()
    {
        VaultAssert.Fails(VaultError.NotFound, () => Store.Open(Passphrase));
        VaultAssert.Fails(VaultError.NotFound, () => Store.OpenWithRecovery("sample"u8));
        Assert.False(Directory.Exists(_sandbox.DataDirectory));

        _sandbox.CreateVault();
        File.Delete(_sandbox.Files.IdentityFile);

        var exception = VaultAssert.Fails(VaultError.NotFound, () => Store.Open(Passphrase));
        Assert.Contains("identity.age", exception.Message);
    }

    [Theory]
    [InlineData("vault.age")]
    [InlineData("identity.age")]
    public void An_existing_file_is_never_overwritten_by_a_new_vault(string remaining)
    {
        _sandbox.CreateVault();
        foreach (var file in new[] { _sandbox.Files.VaultFile, _sandbox.Files.IdentityFile })
        {
            if (Path.GetFileName(file) != remaining)
            {
                File.Delete(file);
            }
        }

        var before = _sandbox.Snapshot();

        var exception = VaultAssert.Fails(VaultError.AlreadyExists, () => Store.Create(Passphrase, withRecovery: true));

        Assert.Contains(remaining, exception.Message);
        Assert.Equal(before, _sandbox.Snapshot());
    }

    [Theory]
    [InlineData("vault.age")]
    [InlineData("identity.age")]
    public void A_damaged_file_is_not_taken_for_a_wrong_passphrase(string name)
    {
        _sandbox.CreateVault();
        var path = Path.Combine(_sandbox.DataDirectory, name);
        var content = File.ReadAllBytes(path);
        foreach (var damaged in new[] { Changed(content), content[..^1], content[..10], [] })
        {
            File.WriteAllBytes(path, damaged);

            var exception = VaultAssert.Fails(VaultError.Corrupted, () => Store.Open(Passphrase));
            Assert.Contains(name, exception.Message);
        }

        static byte[] Changed(byte[] original)
        {
            var copy = (byte[])original.Clone();
            copy[^1] ^= 1;
            return copy;
        }
    }

    [Fact]
    public void Files_of_two_vaults_do_not_open_each_other()
    {
        using var other = new VaultSandbox();
        other.CreateVault();
        _sandbox.CreateVault();

        File.Copy(other.Files.VaultFile, _sandbox.Files.VaultFile, overwrite: true);

        var exception = VaultAssert.Fails(VaultError.Corrupted, () => Store.Open(Passphrase));
        Assert.Contains("do not belong together", exception.Message);

        // An interrupted recovery leaves the same picture, and there is no backup to restore then.
        Assert.Contains("If 'tdkd-broker recover' was interrupted, run it again", exception.Message);
    }

    [Fact]
    public void A_planted_identity_cannot_ask_for_more_memory_than_a_real_one()
    {
        _sandbox.CreateVault();
        var lines = Encoding.Latin1.GetString(File.ReadAllBytes(_sandbox.Files.IdentityFile)).Split('\n');
        lines[1] = lines[1][..^1] + "19";
        File.WriteAllBytes(_sandbox.Files.IdentityFile, Encoding.Latin1.GetBytes(string.Join('\n', lines)));

        VaultAssert.Fails(VaultError.Corrupted, () => Store.Open(Passphrase));
    }

    [Fact]
    public void A_planted_file_cannot_exhaust_the_memory()
    {
        _sandbox.CreateVault();
        using (var stream = File.OpenWrite(_sandbox.Files.VaultFile))
        {
            stream.SetLength(VaultFiles.MaxFileLength + 1);
        }

        var exception = VaultAssert.Fails(VaultError.Corrupted, () => Store.Open(Passphrase));
        Assert.Contains("too large", exception.Message);
    }

    [Fact]
    public void A_caller_that_wraps_the_identity_itself_gets_it_once()
    {
        byte[] identity;
        using (var vault = Store.CreateWithIdentity(withRecovery: false))
        {
            identity = [.. vault.Identity!];
            Assert.Null(vault.RecoveryKey);
            vault.Session.Payload.Profiles.Add(new VaultProfile { Name = "sample-service" });
            vault.Session.Save(vault.Session.Payload);
        }

        Assert.True(Store.Exists);
        Assert.False(File.Exists(_sandbox.Files.IdentityFile));
        using var session = Store.OpenWithIdentity(identity);
        Assert.Equal(["sample-service"], NamesOf(session));
        session.Save(session.Payload);

        // A passphrase would create an identity that the caller does not know, and the service could not start again.
        Assert.Throws<InvalidOperationException>(() => session.ChangePassphrase(Passphrase));
        VaultAssert.Fails(VaultError.AlreadyExists, () => Store.CreateWithIdentity(withRecovery: false));
        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.OpenWithIdentity("sample"u8));
    }

    [Fact]
    public void A_vault_without_recovery_has_no_second_way_in()
    {
        using var vault = Store.Create(Passphrase, withRecovery: false);

        Assert.Null(vault.RecoveryKey);
        Assert.Null(vault.Identity);
        Assert.Null(vault.Session.Payload.RecoveryRecipient);
        Assert.Single(File.ReadLines(_sandbox.Files.VaultFile), line => line.StartsWith("-> ", StringComparison.Ordinal));
    }

    [Fact]
    public void The_recovery_key_opens_the_vault_and_leads_to_a_new_passphrase()
    {
        var recoveryKey = _sandbox.CreateVault();
        File.Delete(_sandbox.Files.IdentityFile);

        using (var session = Store.OpenWithRecovery([.. recoveryKey, (byte)'\n']))
        {
            Assert.Equal(["sample-dev"], NamesOf(session));
            Assert.Throws<InvalidOperationException>(() => session.Save(session.Payload));

            session.ChangePassphrase(OtherPassphrase);

            session.Payload.Profiles.Add(new VaultProfile { Name = "sample-after" });
            session.Save(session.Payload);
        }

        using var reopened = Store.Open(OtherPassphrase);
        Assert.Equal(["sample-dev", "sample-after"], NamesOf(reopened));
        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.Open(Passphrase));
        Store.OpenWithRecovery(recoveryKey).Dispose();
    }

    [Fact]
    public void Another_or_mistyped_recovery_key_opens_nothing()
    {
        using var other = new VaultSandbox();
        var foreignKey = other.CreateVault();
        var mistyped = _sandbox.CreateVault();
        mistyped[^1] = mistyped[^1] == (byte)'Q' ? (byte)'P' : (byte)'Q';

        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.OpenWithRecovery(foreignKey));
        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.OpenWithRecovery(mistyped));
        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.OpenWithRecovery([]));
    }

    [Fact]
    public void Disposing_a_new_vault_wipes_the_secrets_shown_once()
    {
        var vault = Store.CreateWithIdentity(withRecovery: true);

        vault.Dispose();

        Assert.All(vault.RecoveryKey!, value => Assert.Equal(0, value));
        Assert.All(vault.Identity!, value => Assert.Equal(0, value));
    }
}
