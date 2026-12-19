using System.Text;
using Tdkd.TestSupport;

namespace Tdkd.Vault.Tests;

public class StoredKeysTests
{
    [Theory]
    [InlineData("sk-sample-0123456789abcdef0123", "sk-sample-…0123")]
    [InlineData("sk-or-v1-0123456789abcdefa1b2", "sk-or-v1-…a1b2")]
    [InlineData("sample_0123456789abcdefa1b2", "sample_…a1b2")]
    [InlineData("SAMPLE0123456789abcdefa1b2", "…a1b2")]
    [InlineData("sk-sample-Ab-Cdefghijklmnopqrstuv", "sk-sample-…stuv")]
    [InlineData("a-b-c-d-0123456789abcdefa1b2", "a-b-c-…a1b2")]
    [InlineData("sk-sample-0123456789012345", "sk-sample-…2345")]
    [InlineData("a1b2c3d4-e5f6-4a7b-8c9d-0123456789ab", "…89ab")]
    [InlineData("-0123456789abcdefa1b2", "…a1b2")]
    public void The_hint_shows_the_public_prefix_and_the_end_of_a_long_key(string key, string hint)
    {
        using var stored = StoredKeys.Create(Encoding.ASCII.GetBytes(key));

        Assert.Equal(hint, stored.Hint);
    }

    [Theory]
    [InlineData("sk-sample-012345678901234")]
    [InlineData("sk-ab12")]
    [InlineData("my-secret-key")]
    [InlineData("hunter2")]
    public void The_hint_shows_nothing_of_a_short_key(string key)
    {
        using var stored = StoredKeys.Create(Encoding.ASCII.GetBytes(key));

        Assert.Equal("…", stored.Hint);
    }

    [Fact]
    public void Only_the_same_key_matches()
    {
        var sentinel = SentinelKey.Create();
        using var stored = StoredKeys.Create(sentinel.Bytes);
        var other = sentinel.Bytes;
        other[^1] ^= 1;

        Assert.True(stored.Matches(sentinel.Bytes));
        Assert.False(stored.Matches(other));
        Assert.False(stored.Matches(sentinel.Bytes.AsSpan(1)));
        Assert.False(stored.Matches([]));
    }

    [Fact]
    public void The_stored_key_is_a_copy()
    {
        var sentinel = SentinelKey.Create();
        var typed = sentinel.Bytes;
        using var stored = StoredKeys.Create(typed);

        SecretBytes.Zero(typed);

        Assert.True(stored.Matches(sentinel.Bytes));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sample\n0123456789abcdef")]
    [InlineData("sample\t0123456789abcdef")]
    [InlineData("sämple0123456789abcdef")]
    public void A_key_that_no_header_can_carry_is_refused_without_quoting_it(string key)
    {
        var exception = Assert.Throws<ArgumentException>(() => StoredKeys.Create(Encoding.UTF8.GetBytes(key)));

        Assert.DoesNotContain("0123456789abcdef", exception.ToString());
    }
}
