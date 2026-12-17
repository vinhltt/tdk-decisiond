using Tdkd.Contracts.Protocol;
using Tdkd.Vault.Payload;

namespace Tdkd.Vault.Tests.Payload;

public class VaultPayloadTests
{
    [Fact]
    public void Dispose_zeroes_every_stored_key_and_the_recovery_recipient()
    {
        byte[] first = [1, 2, 3], second = [4, 5, 6], recipient = [7, 8, 9];
        var payload = new VaultPayload { RecoveryRecipient = recipient };
        payload.Profiles.Add(ProfileWith("sample-dev", new StoredKey(first, "sample-…0001")));
        payload.Profiles.Add(ProfileWith("sample-work", new StoredKey(second, "sample-…0002")));
        payload.Profiles.Add(ProfileWith("sample-env", new EnvironmentKey("SAMPLE_KEY")));

        payload.Dispose();

        Assert.All([first, second, recipient], buffer => Assert.All(buffer, value => Assert.Equal(0, value)));
    }

    [Fact]
    public void Lookups_are_exact()
    {
        var payload = new VaultPayload();
        payload.Profiles.Add(ProfileWith("sample-dev", new EnvironmentKey("SAMPLE_KEY")));

        Assert.Equal(KeySourceKind.Env, payload.FindProfile("sample-dev")?.FindBinding("openrouter")?.Key?.Source);
        Assert.Null(payload.FindProfile("Sample-Dev"));
        Assert.Null(payload.FindProfile("sample-dev")?.FindBinding("openai"));
    }

    [Fact]
    public void A_new_binding_has_no_limits()
    {
        var binding = new VaultBinding { Name = "openrouter" };

        Assert.Null(binding.AllowedModels);
        Assert.Equal(BudgetLimit.None, binding.Budget);
    }

    [Theory]
    [InlineData(4, 5, true)]
    [InlineData(5, 5, false)]
    [InlineData(6, 5, false)]
    public void Only_an_older_generation_is_a_rollback(long generation, long highestSeen, bool isRollback)
    {
        Assert.Equal(isRollback, new RollbackCheck(generation, highestSeen).IsRollback);
    }

    [Fact]
    public void Copied_secrets_are_independent_of_the_source()
    {
        byte[] source = [1, 2, 3];
        var copy = SecretBytes.Copy(source);

        SecretBytes.Zero(source);

        Assert.Equal([1, 2, 3], copy);
        Assert.Equal([0, 0, 0], source);
    }

    private static VaultProfile ProfileWith(string name, VaultKey key)
    {
        var profile = new VaultProfile { Name = name };
        profile.Bindings.Add(new VaultBinding { Name = "openrouter", Key = key });
        return profile;
    }
}
