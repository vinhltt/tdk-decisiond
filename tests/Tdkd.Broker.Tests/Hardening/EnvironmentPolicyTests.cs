using System.Text.RegularExpressions;
using Tdkd.Broker.Hardening;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Hardening;

public class EnvironmentPolicyTests
{
    [Theory]
    [InlineData("LD_PRELOAD")]
    [InlineData("LD_LIBRARY_PATH")]
    [InlineData("ld_audit")]
    [InlineData("DOTNET_gcServer")]
    [InlineData("COMPlus_gcServer")]
    [InlineData("OPENSSL_CONF")]
    [InlineData("OPENSSL_MODULES")]
    [InlineData("SSL_CERT_FILE")]
    [InlineData("SSL_CERT_DIR")]
    [InlineData("SSLKEYLOGFILE")]
    [InlineData("HTTP_PROXY")]
    [InlineData("https_proxy")]
    [InlineData("ALL_PROXY")]
    [InlineData("NO_PROXY")]
    [InlineData("")]
    [InlineData("SAMPLE=1")]
    public void No_key_comes_from_a_variable_that_steers_the_process(string name)
    {
        Assert.True(EnvironmentPolicy.IsRefusedKeyVariable(name));
    }

    [Theory]
    [InlineData("SAMPLE_API_KEY")]
    [InlineData("OPENROUTER_API_KEY")]
    [InlineData("PROXY_SAMPLE")]
    [InlineData("SAMPLE_LD_KEY")]
    public void An_ordinary_name_may_carry_a_key(string name)
    {
        Assert.False(EnvironmentPolicy.IsRefusedKeyVariable(name));
    }

    [Theory]
    [InlineData("unlock --key-env SAMPLE_A --profile sample --key-env SAMPLE_B", "SAMPLE_A,SAMPLE_B")]
    [InlineData("unlock --key-env=SAMPLE_A --key-env:SAMPLE_B", "SAMPLE_A,SAMPLE_B")]
    [InlineData("unlock --all", "")]
    [InlineData("unlock --key-env", "")]
    [InlineData("unlock -- --key-env SAMPLE_A", "")]
    [InlineData("unlock --key-envelope SAMPLE_A", "")]
    [InlineData("unlock --key-env --all", "--all")]
    public void Key_variables_are_read_from_the_command_line_like_the_constructor_reads_them(string commandLine, string expected)
    {
        var names = EnvironmentPolicy.KeyVariablesNamedBy(commandLine.Split(' '));

        Assert.Equal(expected, string.Join(',', names));
    }

    [Fact]
    public void Only_allowed_and_named_variables_are_expected()
    {
        string[] present = ["HOME", "XDG_RUNTIME_DIR", "SAMPLE_KEY", "PATH", "home", "SAMPLE_OTHER"];

        Assert.Equal(["PATH", "home", "SAMPLE_OTHER"], EnvironmentPolicy.UnexpectedNames(present, ["SAMPLE_KEY"]));
    }

    [Fact]
    public void The_constructor_applies_the_same_lists()
    {
        var source = File.ReadAllText(RepositoryRoot.PathOf("src", "Tdkd.Broker", "Hardening", "Native", "early-hardening.h"));

        Assert.Equal(EnvironmentPolicy.AllowedNames, NativeList(source, "allowed_names"));
        Assert.Equal(EnvironmentPolicy.RefusedPrefixes, NativeList(source, "refused_prefixes"));
        Assert.Equal(EnvironmentPolicy.RefusedNames, NativeList(source, "refused_names"));
        Assert.Contains($"refused_suffix[] = \"{EnvironmentPolicy.RefusedSuffix}\";", source);
        Assert.Contains($"key_variable_option[] = \"{EnvironmentPolicy.KeyVariableOption}\";", source);
    }

    [Fact]
    public void The_constructor_gives_the_same_advice_about_a_pasted_key()
    {
        var source = File.ReadAllText(RepositoryRoot.PathOf("src", "Tdkd.Broker", "Hardening", "Native", "early-hardening.h"));

        Assert.Contains($"\"tdkd-broker: {EnvironmentPolicy.PastedKeyAdvice}\\n\"", Regex.Replace(source, "\"\\s*\"", ""));
    }

    private static string[] NativeList(string source, string name)
    {
        var body = Regex.Match(source, name + @"\[\] = \{(?<items>[^}]*)\}", RegexOptions.Singleline).Groups["items"].Value;
        return [.. Regex.Matches(body, "\"(?<item>[^\"]*)\"").Select(match => match.Groups["item"].Value)];
    }
}
