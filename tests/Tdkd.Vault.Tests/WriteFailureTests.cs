using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;
using static Tdkd.Vault.Tests.VaultSandbox;

namespace Tdkd.Vault.Tests;

/// <summary>
/// The disk fails at one of the writes of an operation. Whatever is reported has to be true for the files it leaves behind:
/// which passphrase opens the vault, and whether a change is in it.
/// </summary>
public sealed class WriteFailureTests : IDisposable
{
    private readonly VaultSandbox _sandbox = new();

    private VaultStore Store => _sandbox.Store;

    public void Dispose() => _sandbox.Dispose();

    /// <summary>The writes are the vault for both identities, identity.age, the vault for the new one, and the generation.</summary>
    [Theory]
    [InlineData(1, false, false, false)]
    [InlineData(1, true, false, false)]
    [InlineData(2, false, false, false)]
    [InlineData(2, true, true, true)]
    [InlineData(3, false, true, true)]
    [InlineData(3, true, true, true)]
    [InlineData(4, false, true, false)]
    [InlineData(4, true, true, false)]
    public void The_message_names_the_passphrase_that_is_in_force(
        int failingWrite, bool isReplaced, bool isChanged, bool mayOldStillCount)
    {
        _sandbox.CreateVault();
        using (var session = FailingStore(failingWrite, isReplaced).Open(Passphrase))
        {
            var failure = Assert.Throws<VaultException>(() => session.ChangePassphrase(OtherPassphrase));

            Assert.Equal(isChanged ? VaultError.ChangedWithFailure : VaultError.NotChanged, failure.Error);
            Assert.StartsWith(
                (isChanged, failingWrite) switch
                {
                    (false, _) => "The passphrase was not changed, so the old one is still in force.",

                    // The old identity.age may come back, and the old passphrase opens the vault then.
                    (true, 2) => "The new passphrase is in force, but the disk did not confirm that it is stored.",
                    (true, _) => "The new passphrase is in force, so keep it.",
                },
                failure.Message);
            Assert.Equal(isChanged && failingWrite == 2, failure.Message.Contains("so keep both"));
            Assert.Contains(FailingFiles.Reason, failure.Message);
            Assert.NotEqual(isChanged, failure.Message.Contains("run the command again"));
            Assert.Equal(mayOldStillCount, failure.Message.Contains("change the passphrase once more"));
        }

        VaultAssert.Fails(
            VaultError.WrongUnlockSecret, () => Store.Open(isChanged ? Passphrase : OtherPassphrase));
        using var reopened = Store.Open(isChanged ? OtherPassphrase : Passphrase);
        Assert.Equal(["sample-dev"], NamesOf(reopened));
        Assert.False(reopened.CheckRollback().IsRollback);
        reopened.Save(reopened.Payload);
    }

    /// <summary>
    /// When the system does not confirm the new identity.age, the old one may be back after a power loss. It has to open the
    /// vault then.
    /// </summary>
    [Fact]
    public void An_unconfirmed_change_survives_the_return_of_the_old_file()
    {
        _sandbox.CreateVault();
        var old = File.ReadAllBytes(_sandbox.Files.IdentityFile);
        using (var session = FailingStore(2, isReplaced: true).Open(Passphrase))
        {
            Assert.Throws<VaultException>(() => session.ChangePassphrase(OtherPassphrase));
        }

        File.WriteAllBytes(_sandbox.Files.IdentityFile, old);

        Store.Open(Passphrase).Dispose();
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [InlineData(2, true, true)]
    [InlineData(3, false, true)]
    [InlineData(4, true, true)]
    public void A_failed_recovery_says_whether_there_is_a_new_passphrase(int failingWrite, bool isReplaced, bool isChanged)
    {
        var recoveryKey = _sandbox.CreateVault();
        using (var session = FailingStore(failingWrite, isReplaced).OpenWithRecovery(recoveryKey))
        {
            var failure = Assert.Throws<VaultException>(() => session.ChangePassphrase(OtherPassphrase));

            Assert.StartsWith(
                (isChanged, failingWrite) switch
                {
                    (false, _) => "The vault has no new passphrase yet.",
                    (true, 2) => "The new passphrase is in force, but the disk did not confirm that it is stored.",
                    (true, _) => "The new passphrase is in force, so keep it.",
                },
                failure.Message);

            // The first write already shuts the old identity out, because nobody here knows it.
            Assert.DoesNotContain("the old one", failure.Message.Replace("The old one does not open the vault any more.", ""));
            Assert.Equal(isChanged && failingWrite == 2, failure.Message.Contains("so keep the recovery key"));
        }

        Store.OpenWithRecovery(recoveryKey).Dispose();
        if (isChanged)
        {
            Store.Open(OtherPassphrase).Dispose();
        }
    }

    /// <summary>
    /// The vault is already closed to the old identity, and the new one was never stored. A user who tries the old passphrase
    /// has to hear that the recovery key still opens the vault, and not that only a backup helps.
    /// </summary>
    [Fact]
    public void Who_tries_the_old_passphrase_after_an_interrupted_recovery_is_sent_back_to_it()
    {
        var recoveryKey = _sandbox.CreateVault();
        using (var session = FailingStore(2, isReplaced: false).OpenWithRecovery(recoveryKey))
        {
            Assert.Throws<VaultException>(() => session.ChangePassphrase(OtherPassphrase));
        }

        var failure = VaultAssert.Fails(VaultError.Corrupted, () => Store.Open(Passphrase));

        Assert.Contains("If 'tdkd-broker recover' was interrupted, run it again", failure.Message);
        using (var session = Store.OpenWithRecovery(recoveryKey))
        {
            session.ChangePassphrase(OtherPassphrase);
        }

        using var recovered = Store.Open(OtherPassphrase);
        Assert.Equal(["sample-dev"], NamesOf(recovered));
    }

    /// <summary>The writes are the vault and the generation.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void A_save_that_took_effect_is_not_reported_as_one_to_repeat(int failingWrite, bool isReplaced)
    {
        _sandbox.CreateVault();
        using (var session = FailingStore(failingWrite, isReplaced).Open(Passphrase))
        {
            session.Payload.Profiles.Add(new VaultProfile { Name = "sample-new" });

            var failure = VaultAssert.Fails(VaultError.ChangedWithFailure, () => session.Save(session.Payload));

            Assert.StartsWith("The change is saved, so do not make it again.", failure.Message);
            Assert.Contains(FailingFiles.Reason, failure.Message);

            // The session knows what is on the disk, so it does not take its own write for the one of another process.
            session.Save(session.Payload);
        }

        using var reopened = Store.Open(Passphrase);
        Assert.Equal(["sample-dev", "sample-new"], NamesOf(reopened));
        Assert.False(reopened.CheckRollback().IsRollback);
    }

    /// <summary>The old vault may be back after a power loss, and must not look like a copy that somebody put there.</summary>
    [Fact]
    public void An_unconfirmed_save_does_not_make_the_old_vault_a_rollback()
    {
        _sandbox.CreateVault();
        var old = File.ReadAllBytes(_sandbox.Files.VaultFile);
        using (var session = FailingStore(1, isReplaced: true).Open(Passphrase))
        {
            Assert.Throws<VaultException>(() => session.Save(session.Payload));
        }

        File.WriteAllBytes(_sandbox.Files.VaultFile, old);

        using var reopened = Store.Open(Passphrase);
        Assert.False(reopened.CheckRollback().IsRollback);
    }

    /// <summary>The recovery key of such a vault was never shown, so nobody may start to use it.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void A_setup_that_fails_leaves_no_vault_behind(int failingWrite, bool isReplaced)
    {
        var failing = FailingStore(failingWrite, isReplaced);

        Assert.ThrowsAny<IOException>(() => failing.Create(Passphrase, withRecovery: true));

        Assert.False(Store.Exists);
        Assert.False(File.Exists(_sandbox.Files.IdentityFile));
        Store.Create(OtherPassphrase, withRecovery: true).Dispose();
        Store.Open(OtherPassphrase).Dispose();
    }

    /// <summary>What is wrong with the disk is the first failure, not that cleaning up after it failed as well.</summary>
    [Fact]
    public void A_setup_that_cannot_clean_up_still_reports_why_it_failed()
    {
        var failing = new VaultStore(new BlockedFiles(_sandbox.DataDirectory, _sandbox.StateDirectory), LowWorkFactor);

        var failure = Assert.ThrowsAny<Exception>(() => failing.Create(Passphrase, withRecovery: true));

        Assert.Equal(FailingFiles.Reason, failure.Message);
        Assert.False(File.Exists(_sandbox.Files.IdentityFile));
    }

    [Fact]
    public void A_rollback_is_accepted_although_the_system_does_not_confirm_it()
    {
        _sandbox.CreateVault();
        var old = File.ReadAllBytes(_sandbox.Files.VaultFile);
        _sandbox.AddProfile("sample-work");
        File.WriteAllBytes(_sandbox.Files.VaultFile, old);

        using (var session = FailingStore(1, isReplaced: true).Open(Passphrase))
        {
            session.AcceptRollback();
        }

        using var reopened = Store.Open(Passphrase);
        Assert.False(reopened.CheckRollback().IsRollback);
    }

    /// <summary>The vault cannot be written, and what is in its place cannot be deleted.</summary>
    private sealed class BlockedFiles(string dataDirectory, string stateDirectory) : VaultFiles(dataDirectory, stateDirectory)
    {
        public override void Replace(string path, ReadOnlySpan<byte> content)
        {
            if (path == VaultFile)
            {
                Directory.CreateDirectory(path);
                throw new IOException(FailingFiles.Reason);
            }

            base.Replace(path, content);
        }
    }

    private VaultStore FailingStore(int failingWrite, bool isReplaced) => new(
        new FailingFiles(_sandbox.DataDirectory, _sandbox.StateDirectory, failingWrite, isReplaced), LowWorkFactor);
}
