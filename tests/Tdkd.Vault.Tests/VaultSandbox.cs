using Tdkd.TestSupport;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;

namespace Tdkd.Vault.Tests;

/// <summary>A vault location that is deleted at the end of the test, with a key derivation that costs almost nothing.</summary>
internal sealed class VaultSandbox : IDisposable
{
    public const int LowWorkFactor = 4;

    private readonly TemporaryDirectory _directory = new();

    public VaultSandbox()
    {
        Files = new VaultFiles(DataDirectory, StateDirectory);
        Store = new VaultStore(Files, LowWorkFactor);
    }

    public static ReadOnlySpan<byte> Passphrase => "sample passphrase"u8;

    public static ReadOnlySpan<byte> OtherPassphrase => "another sample passphrase"u8;

    public string Root => _directory.Root;

    public string DataDirectory => _directory.PathOf("data", "tdkd");

    public string StateDirectory => _directory.PathOf("state", "tdkd");

    public VaultFiles Files { get; }

    public VaultStore Store { get; }

    /// <summary>Creates a vault with recovery and one profile, and returns the recovery key.</summary>
    public byte[] CreateVault(SentinelKey? key = null)
    {
        using var vault = Store.Create(Passphrase, withRecovery: true);
        var payload = vault.Session.Payload;
        payload.Profiles.Add(ProfileWith("sample-dev", key ?? SentinelKey.Create()));
        vault.Session.Save(payload);
        return [.. vault.RecoveryKey!];
    }

    /// <summary>Opens the vault, adds an empty profile and saves.</summary>
    public void AddProfile(string name)
    {
        using var session = Store.Open(Passphrase);
        session.Payload.Profiles.Add(new VaultProfile { Name = name });
        session.Save(session.Payload);
    }

    public Dictionary<string, byte[]> Snapshot() =>
        Directory.GetFiles(Root, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes);

    public static VaultProfile ProfileWith(string name, SentinelKey key)
    {
        var profile = new VaultProfile { Name = name };
        profile.Bindings.Add(new VaultBinding { Name = "openrouter", Key = StoredKeys.Create(key.Bytes) });
        return profile;
    }

    public static string[] NamesOf(IVaultSession session) => [.. session.Payload.Profiles.Select(profile => profile.Name)];

    public void Dispose() => _directory.Dispose();
}
