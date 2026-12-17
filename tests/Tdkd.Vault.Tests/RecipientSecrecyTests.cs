using System.Text;
using Tdkd.TestSupport;
using Tdkd.Vault.Age;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Tests.Age;
using static Tdkd.Vault.Tests.VaultSandbox;

namespace Tdkd.Vault.Tests;

/// <summary>
/// Whoever knows a recipient can forge a vault that the owner's passphrase opens. So no recipient may appear in a file that
/// is not encrypted, in a message, or in the text form of an object.
/// </summary>
public sealed class RecipientSecrecyTests : IDisposable
{
    private readonly VaultSandbox _sandbox = new();
    private readonly StringBuilder _shown = new();
    private readonly List<AgeIdentity> _identities = [];

    public void Dispose()
    {
        _identities.ForEach(identity => identity.Dispose());
        _sandbox.Dispose();
    }

    [Fact]
    public void No_operation_shows_or_stores_a_recipient()
    {
        UseEveryOperation();

        Assert.Equal(4, _identities.Count);
        var shown = _shown.ToString();
        var files = _sandbox.Snapshot();
        foreach (var (file, content) in files.Where(file => !file.Key.EndsWith(".age", StringComparison.Ordinal)))
        {
            Assert.False(content.AsSpan().IndexOf("age1"u8) >= 0, file);
        }

        Assert.DoesNotContain("age1", shown, StringComparison.OrdinalIgnoreCase);
        foreach (var form in _identities.SelectMany(FormsOfRecipient))
        {
            Assert.True(Encoding.UTF8.GetBytes(shown).AsSpan().IndexOf(form) < 0, "A message holds a recipient");
            Assert.All(files, file => Assert.True(file.Value.AsSpan().IndexOf(form) < 0, file.Key));
        }
    }

    [Fact]
    public void The_search_finds_a_recipient_that_is_there()
    {
        using var identity = AgeIdentity.Generate();
        var forms = FormsOfRecipient(identity).ToList();

        Assert.StartsWith("age1", Encoding.ASCII.GetString(forms[0]));
        Assert.Equal(identity.Recipient(), forms[^1]);
        Assert.Equal(6, forms.Count);
    }

    private void UseEveryOperation()
    {
        var store = _sandbox.Store;
        var service = new VaultStore(_sandbox.Root + "/service", _sandbox.Root + "/service-state");
        Show(store);
        ShowFailure(() => store.Open(Passphrase));

        byte[] recoveryKey;
        using (var vault = store.Create(Passphrase, withRecovery: true))
        {
            recoveryKey = [.. vault.RecoveryKey!];
            Remember(recoveryKey);
            vault.Session.Payload.Profiles.Add(ProfileWith("sample-dev", SentinelKey.Create()));
            vault.Session.Save(vault.Session.Payload);
            Show(vault, vault.Session, vault.Session.Payload, vault.Session.CheckRollback());
        }

        RememberMainIdentity(Passphrase);
        using (var vault = service.CreateWithIdentity(withRecovery: false))
        {
            Remember(vault.Identity!);
            Show(vault, vault.Session);
            service.OpenWithIdentity(vault.Identity!).Dispose();
            ShowFailure(() => vault.Session.ChangePassphrase(Passphrase));
        }

        ShowFailure(() => store.Create(Passphrase, withRecovery: true));
        ShowFailure(() => store.Open(OtherPassphrase));
        ShowFailure(() => store.OpenWithRecovery("sample"u8));
        ShowFailure(() => service.OpenWithRecovery(recoveryKey));

        var oldVault = File.ReadAllBytes(_sandbox.Files.VaultFile);
        using (var session = store.Open(Passphrase))
        using (var late = store.Open(Passphrase))
        {
            session.ChangePassphrase(OtherPassphrase);
            ShowFailure(() => late.Save(late.Payload));
            ShowFailure(() => session.Save(new VaultPayload()));
            ShowFailure(() => session.Save(new VaultPayload { RecoveryRecipient = new byte[3] }));
        }

        RememberMainIdentity(OtherPassphrase);
        var newVault = File.ReadAllBytes(_sandbox.Files.VaultFile);
        File.WriteAllBytes(_sandbox.Files.VaultFile, oldVault);
        ShowFailure(() => store.Open(OtherPassphrase));
        using (var session = store.OpenWithRecovery(recoveryKey))
        {
            Show(session, session.CheckRollback());
            ShowFailure(() => session.Save(session.Payload));
            ShowFailure(() => session.ChangePassphrase(Passphrase));
            session.AcceptRollback();
        }

        File.WriteAllBytes(_sandbox.Files.VaultFile, newVault[..^1]);
        ShowFailure(() => store.Open(OtherPassphrase));
        File.WriteAllBytes(_sandbox.Files.VaultFile, newVault);
        ShowFailure(() => VaultPayloadReader.Read(DecryptVault(OtherPassphrase).AsSpan()[..^3]));
        ShowFailure(() => AgeFile.Encrypt([1], [new byte[AgeIdentity.KeyLength]]));
    }

    /// <summary>Includes the stack trace and every inner exception, as a crash report would.</summary>
    private void ShowFailure(Action action) => Show(Assert.ThrowsAny<Exception>(action));

    /// <summary>The random name of the test directory could contain anything, so it is left out.</summary>
    private void Show(params object[] items)
    {
        foreach (var item in items)
        {
            _shown.AppendLine(item.ToString()!.Replace(_sandbox.Root, "", StringComparison.Ordinal));
        }
    }

    private void Remember(ReadOnlySpan<byte> text)
    {
        Assert.True(AgeIdentity.TryParse(text, out var identity));
        _identities.Add(identity);
    }

    private void RememberMainIdentity(ReadOnlySpan<byte> passphrase) =>
        Remember(AgeFile.DecryptWithPassphrase(File.ReadAllBytes(_sandbox.Files.IdentityFile), passphrase, LowWorkFactor));

    private byte[] DecryptVault(ReadOnlySpan<byte> passphrase)
    {
        RememberMainIdentity(passphrase);
        var identity = _identities[^1];
        _identities.RemoveAt(_identities.Count - 1);
        using (identity)
        {
            return AgeFile.Decrypt(File.ReadAllBytes(_sandbox.Files.VaultFile), identity);
        }
    }

    private static IEnumerable<byte[]> FormsOfRecipient(AgeIdentity identity)
    {
        var recipient = identity.Recipient();
        var text = AgeIdentityTests.RecipientTextOf(identity);
        string[] forms =
        [
            text,
            text.ToUpperInvariant(),
            AgeHeader.EncodeBase64(recipient),
            Convert.ToHexString(recipient),
            Convert.ToHexStringLower(recipient),
        ];
        return [.. forms.Select(Encoding.ASCII.GetBytes), recipient];
    }
}
