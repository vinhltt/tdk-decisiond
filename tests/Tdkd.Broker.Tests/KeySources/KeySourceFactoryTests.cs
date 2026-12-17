using Tdkd.Broker.KeySources;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.KeySources;

public class KeySourceFactoryTests
{
    private static readonly KeySourceOptions Options = new(["SAMPLE_KEY"]);

    public static TheoryData<KeySourceKind> Kinds => [.. Enum.GetValues<KeySourceKind>()];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_kind_has_a_source(KeySourceKind kind)
    {
        Assert.Equal(kind, KeySourceFactory.Create(kind, Options).Kind);
    }

    [Fact]
    public void A_stored_key_is_returned_as_a_copy_the_caller_may_zero()
    {
        var sentinel = SentinelKey.Create();
        using var stored = new StoredKey(sentinel.Bytes, "sk-sample-…0001");
        var binding = new VaultBinding { Name = "openrouter", Key = stored };

        var key = new LocalVaultKeySource().Resolve(binding);
        Assert.Equal(sentinel.Bytes, key);

        SecretBytes.Zero(key);
        Assert.Equal(sentinel.Bytes, stored.Value.ToArray());
    }

    [Fact]
    public void A_binding_without_a_stored_key_is_refused()
    {
        var binding = new VaultBinding { Name = "openrouter", Key = new EnvironmentKey("SAMPLE_KEY") };

        Assert.Throws<KeySourceException>(() => new LocalVaultKeySource().Resolve(binding));
    }
}
