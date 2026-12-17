using System.Text;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.KeySources;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

public class KeyStoreTests
{
    private static readonly BudgetKey Binding = new("sample-dev", "openrouter");

    [Theory]
    [InlineData("Authorization", "Bearer ")]
    [InlineData("x-goog-api-key", "")]
    public void The_header_is_the_key_with_the_scheme_of_its_header(string name, string prefix)
    {
        var key = SentinelKey.Create();
        using var keys = new KeyStore();
        keys.Add(Binding, AuthHeaderText.Create(AuthHeader.FromName(name), key.Bytes));
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1/");

        Assert.True(keys.TryAttach(Binding, name, request));

        Assert.Equal(prefix + key.Value, request.Headers.NonValidated[name].ToString());
        Assert.True(keys.Holds(Binding));
        Assert.False(keys.TryAttach(new BudgetKey("sample-dev", "openai"), name, request));
    }

    [Fact]
    public void The_key_is_found_anywhere_in_a_body_and_parts_of_it_are_not()
    {
        var key = SentinelKey.Create();
        var keys = new KeyStore();
        keys.Add(Binding, AuthHeaderText.Create(AuthHeader.Bearer, key.Bytes));

        Assert.True(keys.MayBeIn(Binding, key.Bytes));
        Assert.True(keys.MayBeIn(Binding, Encoding.ASCII.GetBytes($"sssk-sample-{key.Value} sample")));
        Assert.False(keys.MayBeIn(Binding, key.Bytes.AsSpan(0, key.Bytes.Length - 1)));
        Assert.False(keys.MayBeIn(Binding, "Bearer sk-sample-"u8));
        Assert.False(keys.MayBeIn(Binding, ""u8));

        keys.Dispose();
        Assert.True(keys.MayBeIn(Binding, "sample"u8), "Without the key nobody can tell, so the answer is held back");
    }

    [Fact]
    public void A_placeholder_key_does_not_hold_answers_back()
    {
        using var keys = new KeyStore();
        keys.Add(Binding, AuthHeaderText.Create(AuthHeader.Bearer, "sample"u8));

        Assert.False(keys.MayBeIn(Binding, "a sample answer"u8));
    }

    [Fact]
    public void Wiping_overwrites_the_text_that_requests_already_refer_to()
    {
        var key = SentinelKey.Create();
        var keys = new KeyStore();
        keys.Add(Binding, AuthHeaderText.Create(AuthHeader.Bearer, key.Bytes));
        using var sent = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1/");
        keys.TryAttach(Binding, "Authorization", sent);
        var text = sent.Headers.NonValidated["Authorization"].ToString();

        keys.Dispose();
        keys.Dispose();

        Assert.Equal(new string('\0', text.Length), text);
        Assert.True(keys.IsWiped);
        using var later = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1/");
        Assert.False(keys.TryAttach(Binding, "Authorization", later));
        Assert.Empty(later.Headers);
        Assert.Throws<ObjectDisposedException>(() => keys.Add(Binding, AuthHeaderText.Create(AuthHeader.Bearer, key.Bytes)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sk sample")]
    [InlineData("sk-sample\n")]
    [InlineData("sk-sample\r\nX-Other: 1")]
    [InlineData("sk-sample\0")]
    [InlineData("sk-s\u00e4mple")]
    [InlineData("sk-sample\u007f")]
    public void A_key_with_anything_but_visible_ascii_never_becomes_a_header(string key)
    {
        Assert.Throws<FormatException>(() => AuthHeaderText.Create(AuthHeader.Bearer, Encoding.UTF8.GetBytes(key)));
    }

    [Fact]
    public void A_key_longer_than_a_header_should_be_is_refused()
    {
        AuthHeaderText.Create(AuthHeader.Bearer, Enumerable.Repeat((byte)'a', AuthHeaderText.MaxKeyBytes).ToArray()).Dispose();

        Assert.Throws<FormatException>(
            () => AuthHeaderText.Create(AuthHeader.Bearer, Enumerable.Repeat((byte)'a', AuthHeaderText.MaxKeyBytes + 1).ToArray()));
    }

    [Fact]
    public void The_vault_source_hands_out_a_copy_that_outlives_the_vault()
    {
        var key = SentinelKey.Create();
        var binding = new VaultBinding { Name = "openrouter", Key = new StoredKey(key.Bytes, "sk-sample-…0000") };
        var source = new LocalVaultKeySource();

        var copy = source.Resolve(binding);
        binding.Key.Dispose();

        Assert.Equal(key.Bytes, copy);
        Assert.Throws<KeySourceException>(() => source.Resolve(new VaultBinding { Name = "openrouter" }));
        Assert.Throws<KeySourceException>(
            () => source.Resolve(new VaultBinding { Name = "openrouter", Key = new EnvironmentKey("SAMPLE_KEY") }));
    }
}
