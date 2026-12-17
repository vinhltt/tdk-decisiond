using Tdkd.TestSupport;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;
using static Tdkd.Vault.Tests.VaultSandbox;

namespace Tdkd.Vault.Tests;

public sealed class VaultSessionTests : IDisposable
{
    private readonly VaultSandbox _sandbox = new();

    private VaultStore Store => _sandbox.Store;

    private VaultFiles Files => _sandbox.Files;

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void Every_save_counts_one_generation()
    {
        using var vault = Store.Create(Passphrase, withRecovery: false);
        var session = vault.Session;
        Assert.Equal(1, session.Payload.Generation);

        session.Save(session.Payload);
        session.Save(session.Payload);

        Assert.Equal(3, session.Payload.Generation);
        using var reopened = Store.Open(Passphrase);
        Assert.Equal(3, reopened.Payload.Generation);
        Assert.Equal(new RollbackCheck(3, 3), reopened.CheckRollback());
    }

    [Fact]
    public void A_different_payload_object_can_be_saved()
    {
        var key = SentinelKey.Create();
        _sandbox.CreateVault(key);
        StoredKey stored;
        using (var session = Store.Open(Passphrase))
        {
            var original = session.Payload;
            var replacement = new VaultPayload { RecoveryRecipient = original.RecoveryRecipient };
            replacement.Profiles.Add(original.Profiles[0]);
            replacement.Profiles.Add(new VaultProfile { Name = "sample-work" });

            session.Save(replacement);

            Assert.Same(replacement, session.Payload);
            Assert.Equal(3, replacement.Generation);
            stored = (StoredKey)replacement.Profiles[0].Bindings[0].Key!;
            Assert.True(stored.Matches(key.Bytes), "The key both payloads share was wiped too early");
        }

        Assert.All(stored.Value.ToArray(), value => Assert.Equal(0, value));
        using var reopened = Store.Open(Passphrase);
        Assert.Equal(["sample-dev", "sample-work"], NamesOf(reopened));
    }

    [Fact]
    public void A_save_never_makes_the_recovery_key_useless()
    {
        var recoveryKey = _sandbox.CreateVault();
        using var session = Store.Open(Passphrase);

        Assert.Throws<ArgumentException>(() => session.Save(new VaultPayload()));

        Store.OpenWithRecovery(recoveryKey).Dispose();
        session.Save(session.Payload);
    }

    [Fact]
    public void The_second_of_two_writers_is_refused_and_changes_nothing()
    {
        _sandbox.CreateVault();
        using var first = Store.Open(Passphrase);
        using var second = Store.Open(Passphrase);
        first.Payload.Profiles.Add(new VaultProfile { Name = "sample-first" });
        second.Payload.Profiles.Add(new VaultProfile { Name = "sample-second" });

        first.Save(first.Payload);
        var afterFirst = _sandbox.Snapshot();

        VaultAssert.Fails(VaultError.Conflict, () => second.Save(second.Payload));
        VaultAssert.Fails(VaultError.Conflict, () => second.ChangePassphrase(OtherPassphrase));
        VaultAssert.Fails(VaultError.Conflict, () => second.CheckRollback());
        VaultAssert.Fails(VaultError.Conflict, second.AcceptRollback);
        Assert.Equal(afterFirst, _sandbox.Snapshot());

        File.Delete(Files.VaultFile);
        VaultAssert.Fails(VaultError.Conflict, () => first.Save(first.Payload));
        Assert.False(File.Exists(Files.VaultFile));
    }

    [Fact]
    public void Changing_the_passphrase_shuts_out_old_copies_of_the_identity()
    {
        var key = SentinelKey.Create();
        var recoveryKey = _sandbox.CreateVault(key);
        var oldIdentityFile = File.ReadAllBytes(Files.IdentityFile);

        using (var session = Store.Open(Passphrase))
        {
            session.ChangePassphrase(OtherPassphrase);

            Assert.Equal(3, session.Payload.Generation);
            var newIdentityFile = File.ReadAllBytes(Files.IdentityFile);
            File.WriteAllBytes(Files.IdentityFile, oldIdentityFile);
            VaultAssert.Fails(VaultError.Corrupted, () => Store.Open(Passphrase));
            File.WriteAllBytes(Files.IdentityFile, newIdentityFile);

            session.Payload.Profiles.Add(new VaultProfile { Name = "sample-after" });
            session.Save(session.Payload);
        }

        using (var reopened = Store.Open(OtherPassphrase))
        {
            Assert.Equal(["sample-dev", "sample-after"], NamesOf(reopened));
            Assert.True(((StoredKey)reopened.Payload.Profiles[0].Bindings[0].Key!).Matches(key.Bytes));
            Assert.False(reopened.CheckRollback().IsRollback);
        }

        VaultAssert.Fails(VaultError.WrongUnlockSecret, () => Store.Open(Passphrase));
        Store.OpenWithRecovery(recoveryKey).Dispose();
    }

    /// <summary>Stops a change of the passphrase before each of its writes, as a power loss would.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void An_interrupted_change_of_the_passphrase_never_locks_the_user_out(int interruptedWrite)
    {
        var key = SentinelKey.Create();
        _sandbox.CreateVault(key);
        var interrupted = new VaultStore(
            new InterruptedFiles(_sandbox.DataDirectory, _sandbox.StateDirectory, interruptedWrite), LowWorkFactor);
        using (var session = interrupted.Open(Passphrase))
        {
            Assert.Throws<PowerLossException>(() => session.ChangePassphrase(OtherPassphrase));
        }

        // identity.age is the second file to be replaced, and it decides which passphrase counts.
        var isNewPassphrase = interruptedWrite > 2;
        using (var reopened = Store.Open(isNewPassphrase ? OtherPassphrase : Passphrase))
        {
            Assert.False(reopened.CheckRollback().IsRollback);
            Assert.True(((StoredKey)reopened.Payload.Profiles[0].Bindings[0].Key!).Matches(key.Bytes));

            // The next save also removes an identity that the interruption left among the recipients.
            reopened.Save(reopened.Payload);
        }

        Assert.Equal(2, File.ReadLines(Files.VaultFile).Count(line => line.StartsWith("-> X25519 ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void An_interrupted_recovery_can_be_repeated(int interruptedWrite)
    {
        var recoveryKey = _sandbox.CreateVault();
        var interrupted = new VaultStore(
            new InterruptedFiles(_sandbox.DataDirectory, _sandbox.StateDirectory, interruptedWrite), LowWorkFactor);
        using (var session = interrupted.OpenWithRecovery(recoveryKey))
        {
            Assert.Throws<PowerLossException>(() => session.ChangePassphrase(OtherPassphrase));
        }

        using (var session = Store.OpenWithRecovery(recoveryKey))
        {
            Assert.False(session.CheckRollback().IsRollback);
            session.ChangePassphrase(OtherPassphrase);
        }

        using var reopened = Store.Open(OtherPassphrase);
        Assert.Equal(["sample-dev"], NamesOf(reopened));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void An_interrupted_save_leaves_a_vault_that_opens(int interruptedWrite)
    {
        _sandbox.CreateVault();
        var interrupted = new VaultStore(
            new InterruptedFiles(_sandbox.DataDirectory, _sandbox.StateDirectory, interruptedWrite), LowWorkFactor);
        using (var session = interrupted.Open(Passphrase))
        {
            session.Payload.Profiles.Add(new VaultProfile { Name = "sample-new" });
            Assert.Throws<PowerLossException>(() => session.Save(session.Payload));
        }

        using var reopened = Store.Open(Passphrase);
        Assert.Equal(interruptedWrite == 1 ? ["sample-dev"] : ["sample-dev", "sample-new"], NamesOf(reopened));
        Assert.False(reopened.CheckRollback().IsRollback);
        reopened.Save(reopened.Payload);
    }

    [Fact]
    public void An_older_copy_of_the_vault_is_a_rollback_until_the_user_accepts_it()
    {
        _sandbox.CreateVault();
        var oldVault = File.ReadAllBytes(Files.VaultFile);
        _sandbox.AddProfile("sample-work");
        _sandbox.AddProfile("sample-home");

        File.WriteAllBytes(Files.VaultFile, oldVault);

        using (var session = Store.Open(Passphrase))
        {
            var check = session.CheckRollback();
            Assert.Equal(new RollbackCheck(2, 4), check);
            Assert.True(check.IsRollback);
            VaultAssert.Fails(VaultError.RolledBack, () => session.Save(session.Payload));
            VaultAssert.Fails(VaultError.RolledBack, () => session.ChangePassphrase(OtherPassphrase));
            Assert.Equal(oldVault, File.ReadAllBytes(Files.VaultFile));
            Assert.True(session.CheckRollback().IsRollback, "A refused save made the machine forget the newer vault");

            session.AcceptRollback();

            Assert.Equal(new RollbackCheck(2, 2), session.CheckRollback());
            session.Save(session.Payload);
        }

        using var reopened = Store.Open(Passphrase);
        Assert.Equal(new RollbackCheck(3, 3), reopened.CheckRollback());
    }

    [Fact]
    public void A_vault_from_another_machine_becomes_the_highest_generation_seen()
    {
        _sandbox.CreateVault();
        File.Delete(Files.GenerationFile);
        using var session = Store.Open(Passphrase);

        Assert.Equal(new RollbackCheck(2, 0), session.CheckRollback());
        Assert.Equal(new RollbackCheck(2, 2), session.CheckRollback());
    }

    [Fact]
    public void A_copy_of_a_deleted_vault_is_a_rollback_for_the_next_vault()
    {
        _sandbox.CreateVault();
        var oldFiles = new[] { Files.VaultFile, Files.IdentityFile }.Select(file => (file, File.ReadAllBytes(file))).ToList();
        File.Delete(Files.VaultFile);
        File.Delete(Files.IdentityFile);
        using (var vault = Store.Create(OtherPassphrase, withRecovery: false))
        {
            Assert.Equal(new RollbackCheck(3, 3), vault.Session.CheckRollback());
        }

        foreach (var (file, content) in oldFiles)
        {
            File.WriteAllBytes(file, content);
        }

        using var session = Store.Open(Passphrase);
        Assert.True(session.CheckRollback().IsRollback);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1\n")]
    [InlineData("sample")]
    [InlineData("99999999999999999999")]
    public void A_damaged_record_of_the_generation_is_not_taken_for_a_first_use(string content)
    {
        _sandbox.CreateVault();
        File.WriteAllText(Files.GenerationFile, content);
        using var session = Store.Open(Passphrase);

        var exception = VaultAssert.Fails(VaultError.Corrupted, () => session.CheckRollback());

        Assert.Contains(Files.GenerationFile, exception.Message);
        session.AcceptRollback();
        Assert.Equal(new RollbackCheck(2, 2), session.CheckRollback());
    }

    [Fact]
    public void A_closed_session_is_wiped_and_refuses_to_work()
    {
        _sandbox.CreateVault();
        var session = Store.Open(Passphrase);
        var payload = session.Payload;
        var stored = (StoredKey)payload.Profiles[0].Bindings[0].Key!;

        session.Dispose();
        session.Dispose();

        Assert.All(stored.Value.ToArray(), value => Assert.Equal(0, value));
        Assert.All(payload.RecoveryRecipient!, value => Assert.Equal(0, value));
        Assert.Throws<ObjectDisposedException>(() => session.Payload);
        Assert.Throws<ObjectDisposedException>(() => session.Save(payload));
        Assert.Throws<ObjectDisposedException>(() => session.ChangePassphrase(OtherPassphrase));
        Assert.Throws<ObjectDisposedException>(() => session.CheckRollback());
        Assert.Throws<ObjectDisposedException>(session.AcceptRollback);
    }
}
