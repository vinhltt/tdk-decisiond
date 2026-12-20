using Tdkd.Broker.Hardening;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Hardening;

public class ProcessHardeningTests
{
    private static readonly ProcessState Protected = new(
        EarlyProtection.Complete,
        Dumpable: 0,
        CoreLimit: 0,
        VariableNames: ["HOME", "TERM", "XDG_RUNTIME_DIR"],
        Arguments: ["unlock", "--all"]);

    [Fact]
    public void A_protected_process_with_a_clean_environment_passes()
    {
        ProcessHardening.Check(Protected);
        ProcessHardening.Check(Protected with
        {
            VariableNames = ["HOME", "SAMPLE_KEY"],
            Arguments = ["unlock", "--key-env", "SAMPLE_KEY"],
        });
    }

    [Fact]
    public void A_dumpable_process_is_refused()
    {
        Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.Check(Protected with { Dumpable = 1 }));
        Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.Check(Protected with { Dumpable = -1 }));
    }

    [Fact]
    public void A_process_that_may_write_a_core_dump_is_refused()
    {
        Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.Check(Protected with { CoreLimit = ulong.MaxValue }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_program_whose_constructor_did_not_finish_is_refused(int early)
    {
        var state = Protected with { Early = (EarlyProtection)early };

        Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.Check(state));
    }

    [Theory]
    [InlineData("LD_PRELOAD")]
    [InlineData("DOTNET_gcServer")]
    [InlineData("HTTPS_PROXY")]
    [InlineData("SSL_CERT_FILE")]
    [InlineData("PATH")]
    [InlineData("SAMPLE_KEY")]
    public void A_variable_that_survived_the_cleanup_is_refused(string name)
    {
        var state = Protected with { VariableNames = ["HOME", name] };

        var exception = Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.Check(state));
        Assert.DoesNotContain(name, exception.Message);
    }

    [Theory]
    [InlineData("LD_PRELOAD")]
    [InlineData("OPENSSL_CONF")]
    [InlineData("https_proxy")]
    public void A_key_option_that_names_a_dangerous_variable_is_refused_without_repeating_it(string name)
    {
        var state = Protected with { VariableNames = ["HOME", name], Arguments = ["unlock", "--key-env", name] };

        var exception = Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.Check(state));
        Assert.DoesNotContain(name, exception.Message);
        Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.CheckKeyVariables(["HOME"], [name]));
    }

    [Fact]
    public void A_key_pasted_as_a_variable_name_is_not_repeated()
    {
        var sentinel = SentinelKey.Create();
        var state = Protected with { VariableNames = ["HOME", sentinel.Value] };

        var exception = Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.Check(state));

        Assert.False(sentinel.IsIn(exception.Message));
    }

    /// <summary>Some keys could be the name of a variable. What gives them away is that there is no such variable.</summary>
    [Theory]
    [InlineData("KEY")]
    [InlineData("")]
    [InlineData("1SAMPLE")]
    [InlineData("SAMPLE KEY")]
    [InlineData("c2FtcGxl==")]
    [InlineData("sample_0a1b2c3d4e5f60718293a4b5")]
    [InlineData("SampleKey0a1b2c3d4e5f")]
    public void A_key_in_place_of_the_name_is_refused_with_advice_and_without_repeating_it(string given)
    {
        given = given == "KEY" ? SentinelKey.Create().Value : given;

        var exception = Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.CheckKeyVariables(["HOME"], [given]));

        Assert.True(given.Length == 0 || !exception.Message.Contains(given), "The message repeats what was given");
        Assert.Contains("history of your shell", exception.Message);
    }

    [Fact]
    public void A_variable_that_is_set_may_have_any_name_that_a_shell_accepts()
    {
        var allowed = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";

        ProcessHardening.CheckKeyVariables([allowed, "sample_key", "SampleKey2"], ["sample_key", "SampleKey2"]);
    }

    [Fact]
    public void The_parsed_options_must_account_for_every_variable()
    {
        var allowed = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";
        ProcessHardening.CheckKeyVariables([allowed, "SAMPLE_KEY"], ["SAMPLE_KEY"]);

        Assert.Throws<UnsafeEnvironmentException>(() => ProcessHardening.CheckKeyVariables([allowed, "SAMPLE_KEY"], []));
    }
}
