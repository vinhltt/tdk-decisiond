using System.Runtime.Versioning;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources;
using Tdkd.TestSupport;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.KeySources;

[UnsupportedOSPlatform("windows")]
[Collection(NativeEnvironment.Collection)]
public sealed class EnvKeySourceTests
{
    public EnvKeySourceTests() =>
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows, keys come only from the vault");

    [Fact]
    public void The_key_is_the_value_of_the_variable_every_time_it_is_asked_for()
    {
        var sentinel = SentinelKey.Create();
        NativeEnvironment.SetVariable("SAMPLE_ENV_SET", sentinel.Value);
        var source = new EnvKeySource(new KeySourceOptions(["SAMPLE_ENV_OTHER", "SAMPLE_ENV_SET"]));

        var first = source.Resolve(BindingFor("SAMPLE_ENV_SET"));
        Assert.Equal(sentinel.Bytes, first);

        // The caller zeroes what it got, and a second binding may use the same variable.
        SecretBytes.Zero(first);
        Assert.Equal(sentinel.Bytes, source.Resolve(BindingFor("SAMPLE_ENV_SET")));
    }

    [Fact]
    public void A_variable_the_command_line_does_not_name_is_refused_by_its_name()
    {
        var sentinel = SentinelKey.Create();
        NativeEnvironment.SetVariable("SAMPLE_ENV_UNNAMED", sentinel.Value);

        var exception = Assert.Throws<KeySourceException>(
            () => new EnvKeySource(new KeySourceOptions(["SAMPLE_ENV_OTHER"])).Resolve(BindingFor("SAMPLE_ENV_UNNAMED")));

        Assert.Contains("SAMPLE_ENV_UNNAMED", exception.Message);
        Assert.Contains("--key-env", exception.Message);
        Assert.False(sentinel.IsIn(exception.Message));
    }

    [Fact]
    public void A_variable_that_is_missing_or_empty_is_refused_by_its_name()
    {
        NativeEnvironment.SetVariable("SAMPLE_ENV_EMPTY", "");

        foreach (var variable in (string[])["SAMPLE_ENV_MISSING", "SAMPLE_ENV_EMPTY"])
        {
            var exception = Assert.Throws<KeySourceException>(
                () => new EnvKeySource(new KeySourceOptions([variable])).Resolve(BindingFor(variable)));

            Assert.Contains($"{variable}, which is not set", exception.Message);
            Assert.Contains("openrouter", exception.Message);
        }
    }

    [Fact]
    public void A_key_that_was_stored_as_the_name_of_a_variable_is_not_repeated()
    {
        var sentinel = SentinelKey.Create();

        var exception = Assert.Throws<KeySourceException>(
            () => new EnvKeySource(new KeySourceOptions([])).Resolve(BindingFor(sentinel.Value)));

        Assert.False(sentinel.IsIn(exception.Message));
        Assert.Contains("replace it at its provider", exception.Message);
        Assert.DoesNotContain("Set the variable", exception.Message);
    }

    [Fact]
    public void A_binding_with_another_source_is_refused()
    {
        using var stored = new StoredKey(SentinelKey.Create().Bytes, "sk-sample-…0000");
        var binding = new VaultBinding { Name = "openrouter", Key = stored };

        Assert.Throws<KeySourceException>(() => new EnvKeySource(new KeySourceOptions(["SAMPLE_KEY"])).Resolve(binding));
    }

    [Fact]
    public void No_key_comes_from_a_variable_that_stays_in_the_environment()
    {
        Assert.All(EnvironmentPolicy.AllowedNames, name => Assert.Contains(
            "stays in the environment",
            Assert.Throws<KeySourceException>(
                () => new EnvKeySource(new KeySourceOptions([name])).Resolve(BindingFor(name))).Message));
    }

    private static VaultBinding BindingFor(string variable) =>
        new() { Name = "openrouter", Key = new EnvironmentKey(variable) };
}
