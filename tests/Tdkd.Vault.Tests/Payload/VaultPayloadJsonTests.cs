using System.Text;
using System.Text.Json;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;

namespace Tdkd.Vault.Tests.Payload;

public class VaultPayloadJsonTests
{
    [Fact]
    public void Everything_a_payload_can_hold_survives()
    {
        var sentinel = SentinelKey.Create();
        using var payload = FullPayload(sentinel);

        using var copy = VaultPayloadReader.Read(Write(payload, generation: 7));

        Assert.Equal(7, copy.Generation);
        Assert.Equal(payload.RecoveryRecipient, copy.RecoveryRecipient);
        Assert.Equal(["sample-dev", "sample-empty"], copy.Profiles.Select(profile => profile.Name));
        Assert.Equal("openrouter", copy.Profiles[0].DefaultBinding);
        Assert.Null(copy.Profiles[1].DefaultBinding);
        Assert.Empty(copy.Profiles[1].Bindings);

        var bindings = copy.Profiles[0].Bindings;
        Assert.Equal(["openrouter", "cloudflare", "sample-gateway", "sample-local"], bindings.Select(binding => binding.Name));

        var stored = Assert.IsType<StoredKey>(bindings[0].Key);
        Assert.True(stored.Matches(sentinel.Bytes));
        Assert.Equal("sk-sample-…" + sentinel.Value[^4..], stored.Hint);
        Assert.Equal(["typesafe/jev-1.16", "mẫu \"sample\""], bindings[0].AllowedModels);
        Assert.Equal(new BudgetLimit(100, 2_000_000_000_000), bindings[0].Budget);
        Assert.Null(bindings[0].Endpoint);

        Assert.Equal("SAMPLE_KEY", Assert.IsType<EnvironmentKey>(bindings[1].Key).Variable);
        Assert.Equal("sample-account", bindings[1].AccountId);
        Assert.Equal([], bindings[1].AllowedModels);
        Assert.Equal(new BudgetLimit(null, 5), bindings[1].Budget);

        var helper = Assert.IsType<HelperKey>(bindings[2].Key);
        Assert.Equal("/usr/bin/sample", helper.FileName);
        Assert.Equal(new string('a', 64), helper.Sha256);
        Assert.Equal(["read", "op://sample/key \\ \"x\"", ""], helper.Arguments);
        Assert.Equal(["HOME"], helper.PassedVariables);
        var endpoint = bindings[2].Endpoint!;
        Assert.Equal(UpstreamOrigin.Parse("https://gw.sample.example:8443"), endpoint.Origin);
        Assert.Equal(WireFormat.OpenAiDecisions, endpoint.Format);
        Assert.Equal(new AuthHeader("x-api-key", null), endpoint.Auth);
        Assert.Equal("-----BEGIN CERTIFICATE-----\nAB+/\n-----END CERTIFICATE-----\n", endpoint.CaCertificatePem);

        Assert.Null(bindings[3].Key);
        Assert.Null(bindings[3].AllowedModels);
        Assert.Equal(BudgetLimit.None, bindings[3].Budget);
        Assert.Equal(AuthHeader.Bearer, bindings[3].Endpoint!.Auth);
        Assert.Null(bindings[3].Endpoint!.CaCertificatePem);
    }

    [Fact]
    public void A_key_with_every_printable_character_survives_and_is_plain_text_in_the_vault()
    {
        var key = Enumerable.Range(' ', '~' - ' ' + 1).Select(value => (byte)value).ToArray();
        using var payload = PayloadWith(StoredKeys.Create(key));

        var text = Write(payload, generation: 1);
        using var copy = VaultPayloadReader.Read(text);

        Assert.True(((StoredKey)copy.Profiles[0].Bindings[0].Key!).Matches(key));
        using var json = JsonDocument.Parse(text);
        var value = json.RootElement.GetProperty("profiles")[0].GetProperty("bindings")[0].GetProperty("key").GetProperty("value");
        Assert.Equal(Encoding.ASCII.GetString(key), value.GetString());
    }

    [Fact]
    public void A_payload_larger_than_the_first_buffer_survives()
    {
        using var payload = new VaultPayload();
        for (var i = 0; i < 500; i++)
        {
            payload.Profiles.Add(new VaultProfile { Name = $"sample-{i}" });
        }

        using var copy = VaultPayloadReader.Read(Write(payload, generation: 1));

        Assert.Equal(payload.Profiles.Select(profile => profile.Name), copy.Profiles.Select(profile => profile.Name));
    }

    [Fact]
    public void A_key_or_recipient_that_could_not_be_read_back_is_not_written()
    {
        using var badKey = PayloadWith(new StoredKey([0xff, 0x00], "…"));
        using var badRecipient = new VaultPayload { RecoveryRecipient = new byte[31] };

        Assert.Throws<ArgumentException>(() => Write(badKey, generation: 1));
        Assert.Throws<ArgumentException>(() => Write(badRecipient, generation: 1));
    }

    [Fact]
    public void A_vault_of_a_newer_version_is_named_as_such()
    {
        var exception = AssertCorrupted("""{"schema_version":2,"generation":1,"profiles":[],"sample":{}}""");

        Assert.Contains("newer version", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"generation":1,"schema_version":1}""")]
    [InlineData("""{"schema_version":1}""")]
    [InlineData("""{"schema_version":1,"generation":0}""")]
    [InlineData("""{"schema_version":1,"generation":-1}""")]
    [InlineData("""{"schema_version":1,"generation":1.5}""")]
    [InlineData("""{"schema_version":1,"generation":99999999999999999999}""")]
    [InlineData("""{"schema_version":1,"generation":"1"}""")]
    [InlineData("""{"schema_version":1,"generation":1""")]
    [InlineData("""{"schema_version":1,"generation":1}{}""")]
    [InlineData("""{"schema_version":1,"generation":1,"sample":1}""")]
    [InlineData("""{"schema_version":1,"generation":1,"profiles":5}""")]
    [InlineData("""{"schema_version":1,"generation":1,"profiles":{}}""")]
    [InlineData("""{"schema_version":1,"generation":1,"profiles":[5]}""")]
    [InlineData("""{"schema_version":1,"generation":1,"profiles":[{}]}""")]
    [InlineData("""{"schema_version":1,"generation":1,"profiles":[{"name":null}]}""")]
    [InlineData("""{"schema_version":1,"generation":1,"recovery_recipient":"AAAA"}""")]
    [InlineData("""{"schema_version":1,"generation":1,"recovery_recipient":"!"}""")]
    public void Text_that_the_product_never_writes_is_refused(string text) => AssertCorrupted(text);

    [Theory]
    [InlineData("""{"source":"local-vault","value":"SAMPLE"}""")]
    [InlineData("""{"source":"local-vault","hint":"…"}""")]
    [InlineData("""{"source":"sample","value":"SAMPLE","hint":"…"}""")]
    [InlineData("""{"source":"env"}""")]
    [InlineData("""{"source":"exec","file_name":"/usr/bin/sample"}""")]
    [InlineData("""{"value":"SAMPLE","hint":"…"}""")]
    [InlineData("""{"source":"local-vault","value":"SAMPLE","hint":"…","sample":"SAMPLE"}""")]
    [InlineData("\"SAMPLE\"")]
    public void An_incomplete_key_is_refused_without_quoting_it(string key)
    {
        var exception = AssertCorrupted(
            $$"""{"schema_version":1,"generation":1,"profiles":[{"name":"p","bindings":[{"name":"b","key":{{key}}}]}]}""");

        Assert.DoesNotContain("SAMPLE", exception.ToString());
    }

    private static VaultException AssertCorrupted(string text)
    {
        var exception = Assert.Throws<VaultException>(() => VaultPayloadReader.Read(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(VaultError.Corrupted, exception.Error);
        return exception;
    }

    private static byte[] Write(VaultPayload payload, long generation)
    {
        using var output = new SecretBufferWriter();
        VaultPayloadWriter.Write(payload, generation, output);
        return output.Written.ToArray();
    }

    private static VaultPayload PayloadWith(VaultKey key)
    {
        var profile = new VaultProfile { Name = "sample-dev" };
        profile.Bindings.Add(new VaultBinding { Name = "openrouter", Key = key });
        var payload = new VaultPayload();
        payload.Profiles.Add(profile);
        return payload;
    }

    private static VaultPayload FullPayload(SentinelKey sentinel)
    {
        var payload = PayloadWith(StoredKeys.Create(sentinel.Bytes));
        payload.RecoveryRecipient = [.. Enumerable.Range(0, 32).Select(value => (byte)(value * 8))];
        var profile = payload.Profiles[0];
        profile.DefaultBinding = "openrouter";
        profile.Bindings[0].AllowedModels = ["typesafe/jev-1.16", "mẫu \"sample\""];
        profile.Bindings[0].Budget = new BudgetLimit(100, 2_000_000_000_000);
        profile.Bindings.Add(new VaultBinding
        {
            Name = "cloudflare",
            Key = new EnvironmentKey("SAMPLE_KEY"),
            AccountId = "sample-account",
            AllowedModels = [],
            Budget = new BudgetLimit(null, 5),
        });
        profile.Bindings.Add(new VaultBinding
        {
            Name = "sample-gateway",
            Endpoint = new VaultEndpoint
            {
                Origin = UpstreamOrigin.Parse("https://gw.sample.example:8443"),
                Format = WireFormat.OpenAiDecisions,
                Auth = new AuthHeader("x-api-key", null),
                CaCertificatePem = "-----BEGIN CERTIFICATE-----\nAB+/\n-----END CERTIFICATE-----\n",
            },
            Key = new HelperKey
            {
                FileName = "/usr/bin/sample",
                Sha256 = new string('a', 64),
                Arguments = ["read", "op://sample/key \\ \"x\"", ""],
                PassedVariables = ["HOME"],
            },
        });
        profile.Bindings.Add(new VaultBinding
        {
            Name = "sample-local",
            Endpoint = new VaultEndpoint
            {
                Origin = UpstreamOrigin.Parse("http://127.0.0.1:8080"),
                Format = WireFormat.SystemOne,
                Auth = AuthHeader.Bearer,
            },
        });
        payload.Profiles.Add(new VaultProfile { Name = "sample-empty" });
        return payload;
    }
}
