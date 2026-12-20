using Tdkd.Contracts;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

public sealed class EndpointCommandTests : IDisposable
{
    private const string Origin = "https://gateway.sample.example:8443";
    private const string HttpQuestion = "Use the key over http all the same? [y/N]";

    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task An_endpoint_is_stored_with_its_key_and_the_content_of_its_certificate_file()
    {
        _world.WithProfile();
        var key = _world.NewSecret();
        using var authority = new TestCertificateAuthority();
        using var other = new TestCertificateAuthority();
        var caFile = _world.PathOf("ca.pem");
        File.WriteAllText(
            caFile,
            $"sample comment\n{authority.CertificatePem}\n-----BEGIN PRIVATE KEY-----\nc2FtcGxl\n-----END PRIVATE KEY-----\n{other.CertificatePem}\n");

        var added = await AddAsync(
            "sample-gw", _world.UserWithPassphrase.Types($"Key for sample-gw, sent only to {Origin}", key),
            header: "x-api-key", more: ["--ca-file", caFile]);
        File.Delete(caFile);
        var list = await _world.RunAsync(_world.UserWithPassphrase, "endpoint", "list");

        Assert.Equal((ExitCodes.Success, ""), (added.ExitCode, added.Error));
        Assert.Contains($"with the key sk-sample-…{key.Value[^4..]}", added.Output);
        Assert.Contains("sample-gw is now the default provider of sample-dev", added.Output);
        Assert.Equal(
            $"""
            PROFILE     ENDPOINT   ORIGIN                               FORMAT     KEY
            sample-dev  sample-gw  {Origin}  systemone  yes
            """.ReplaceLineEndings(),
            list.Output.Trim());
        _world.Read(payload =>
        {
            var binding = Assert.Single(payload.Profiles[0].Bindings);
            Assert.True(((StoredKey)binding.Key!).Matches(key.Bytes));
            Assert.Equal((Origin, "x-api-key", null), (binding.Endpoint!.Origin.ToString(), binding.Endpoint.Auth.Name, binding.Endpoint.Auth.Scheme));
            Assert.Equal(
                $"{authority.CertificatePem}\n{other.CertificatePem}".ReplaceLineEndings("\n"),
                binding.Endpoint.CaCertificatePem!.ReplaceLineEndings("\n"));
            return true;
        });
    }

    [Theory]
    [InlineData("openrouter", Origin, "Authorization", "built-in provider")]
    [InlineData("OpenRouter", Origin, "Authorization", "built-in provider")]
    [InlineData("-sample", Origin, "Authorization", "1 to 64 letters")]
    [InlineData("sample-gw", "http://gateway.sample.example", "Authorization", "Plain http is allowed only for")]
    [InlineData("sample-gw", "http://192.0.2.1:8080", "Authorization", "Plain http is allowed only for")]
    [InlineData("sample-gw", "ftp://gateway.sample.example", "Authorization", "must use https")]
    [InlineData("sample-gw", "gateway.sample.example", "Authorization", "must look like")]
    [InlineData("sample-gw", "https://sample.example/v1", "Authorization", "must not contain")]
    [InlineData("sample-gw", Origin, "Host", "--auth-header")]
    [InlineData("sample-gw", Origin, "x api key", "--auth-header")]
    [InlineData("sample-gw", Origin, "X-Tdkd-Profile", "--auth-header")]
    [InlineData("sample-gw", Origin, "", "--auth-header")]
    public async Task What_unlock_would_refuse_is_refused_before_the_passphrase(
        string name, string origin, string header, string reason)
    {
        var result = await _world.RunAsync(
            new UserAtTerminal(), "endpoint", "add", "--profile", CommandWorld.Profile, $"--origin={origin}", "--format", "systemone",
            $"--auth-header={header}", "--", name);

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains(reason, result.Error);
    }

    [Theory]
    [InlineData("sample")]
    [InlineData("")]
    [InlineData("-----BEGIN CERTIFICATE-----\nc2FtcGxl\n-----END CERTIFICATE-----\n")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nc2FtcGxl\n-----END PRIVATE KEY-----\n")]
    public async Task A_file_without_a_certificate_is_refused(string content)
    {
        var caFile = _world.PathOf("ca.pem");
        File.WriteAllText(caFile, content);

        var invalid = await AddAsync("sample-gw", new UserAtTerminal(), more: ["--ca-file", caFile]);
        var missing = await AddAsync("sample-gw", new UserAtTerminal(), more: ["--ca-file", caFile + ".missing"]);

        Assert.Equal((ExitCodes.InvalidUsage, ExitCodes.InvalidUsage), (invalid.ExitCode, missing.ExitCode));
        Assert.Contains("holds no valid certificate", invalid.Error);
        Assert.Contains("There is no file", missing.Error);
    }

    [Fact]
    public async Task A_certificate_for_an_origin_without_tls_is_refused()
    {
        var result = await AddAsync(
            "sample-gw", new UserAtTerminal(), origin: "http://127.0.0.1:8080", more: ["--ca-file", _world.PathOf("ca.pem")]);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("only for an https origin", result.Error);
    }

    [Fact]
    public async Task A_local_endpoint_may_use_http_and_have_no_key()
    {
        _world.WithProfile();

        var result = await AddAsync(
            "sample-local", _world.UserWithPassphrase.Types("Enter for none", () => ""), origin: "http://127.0.0.1:8080");
        var list = await _world.RunAsync(_world.UserWithPassphrase, "endpoint", "list", "--profile", "sample-dev");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("without a key", result.Output);
        Assert.EndsWith("systemone  no", list.Output.Trim());
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://[::1]:8080")]
    public async Task A_key_goes_over_http_only_after_a_warning_and_a_yes(string origin)
    {
        _world.WithProfile();
        var key = _world.NewSecret();

        foreach (var answer in new[] { "", "n" })
        {
            var declined = await AddAsync(
                "sample-local", _world.UserWithPassphrase.Types("Enter for none", key).Answers(HttpQuestion, answer), origin);

            Assert.Equal((ExitCodes.InvalidUsage, ""), (declined.ExitCode, declined.Output));
            Assert.Empty(_world.Read(payload => payload.Profiles[0].Bindings));
        }

        var added = await AddAsync(
            "sample-local", _world.UserWithPassphrase.Types("Enter for none", key).Answers(HttpQuestion, "y"), origin);

        Assert.Equal((ExitCodes.Success, ""), (added.ExitCode, added.Error));
        Assert.Contains($"the program that answers at {origin} gets the key", added.User.Prose);
        Assert.Contains("another account", added.User.Prose);
        Assert.Contains("The broker service has the same limit", added.User.Prose);
        Assert.Contains("has to prove itself", added.User.Prose);
        Assert.Contains("--ca-file", added.User.Prose);
        Assert.True(_world.Read(payload => ((StoredKey)payload.Profiles[0].Bindings[0].Key!).Matches(key.Bytes)));
    }

    [Fact]
    public async Task A_key_for_an_http_address_that_is_a_name_is_refused_with_the_right_spelling()
    {
        _world.WithProfile();

        var result = await AddAsync(
            "sample-local", _world.UserWithPassphrase.Types("Enter for none", _world.NewSecret()), origin: "http://localhost:8080");

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains("http://127.0.0.1:8080 or http://[::1]:8080", result.Error);
        Assert.Empty(_world.Read(payload => payload.Profiles[0].Bindings));
    }

    [Theory]
    [InlineData("http://localhost:8080", "")]
    [InlineData("https://localhost:8443", "sk-sample-0123456789")]
    public async Task A_name_for_this_machine_is_fine_without_a_key_or_with_tls(string origin, string key)
    {
        _world.WithProfile();

        var result = await AddAsync(
            "sample-local", _world.UserWithPassphrase.Types("Enter for none", () => key), origin: origin);

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal(key.Length > 0, _world.Read(payload => payload.Profiles[0].Bindings[0].Key is not null));
    }

    [Fact]
    public async Task A_declared_endpoint_is_not_redirected_by_a_second_declaration()
    {
        _world.WithProfile(CommandWorld.Endpoint("sample-gw", _world.NewSecret()));

        var result = await AddAsync("sample-gw", _world.UserWithPassphrase);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("already has an endpoint sample-gw", result.Error);
        Assert.Equal("https://sample.example", _world.Read(payload => payload.Profiles[0].Bindings[0].Endpoint!.Origin.ToString()));
    }

    [Fact]
    public async Task Removing_an_endpoint_asks_first_and_leaves_built_in_providers_alone()
    {
        _world.WithProfile(
            CommandWorld.Endpoint("sample-gw", _world.NewSecret()), CommandWorld.Provider("openrouter", _world.NewSecret()));

        var builtIn = await RemoveAsync("openrouter", _world.UserWithPassphrase);
        var declined = await RemoveAsync("sample-gw", _world.UserWithPassphrase.Answers("Remove endpoint sample-gw (https://sample.example)", ""));
        var removed = await RemoveAsync("sample-gw", _world.UserWithPassphrase.Answers("and its key", "y"));

        Assert.Contains("tdkd-broker key rm", builtIn.Error);
        Assert.Equal(ExitCodes.InvalidUsage, declined.ExitCode);
        Assert.Equal(ExitCodes.Success, removed.ExitCode);
        Assert.Contains("until you revoke it at its provider", removed.User.Prose);
        Assert.Contains("sample-gw was the default provider", removed.Output);
        _world.Read(payload =>
        {
            Assert.Equal("openrouter", Assert.Single(payload.Profiles[0].Bindings).Name);
            Assert.Null(payload.Profiles[0].DefaultBinding);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_endpoint_command_works_in_a_terminal(bool redirect)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");
        _world.WithProfile();

        (string[] Args, PtyStep[] Steps, string Expected)[] commands =
        [
            (["endpoint", "add", "sample-gw", "--profile", "sample-dev", "--origin", Origin, "--format", "systemone", "--auth-header", "x-api-key"],
                [_world.TypePassphrase(), _world.TypeSecret("Key for sample-gw", _world.NewSecret())], "Added endpoint sample-gw"),
            (["endpoint", "list"], [_world.TypePassphrase()], Origin),
            (["endpoint", "rm", "sample-gw", "--profile", "sample-dev"],
                [_world.TypePassphrase(), PtyStep.TypeText("[y/N] ", "y\n")], "Removed endpoint sample-gw"),
        ];
        foreach (var (args, steps, expected) in commands)
        {
            var (exitCode, output) = await _world.RunInTerminalAsync(redirect, steps, args);

            Assert.True(exitCode == ExitCodes.Success, $"{string.Join(' ', args)} ended with {exitCode}:\n{output}");
            Assert.Contains(expected, output);
        }
    }

    private Task<CommandResult> AddAsync(
        string name, UserAtTerminal user, string origin = Origin, string header = "Authorization", string[]? more = null) =>
        _world.RunAsync(
            user,
            [
                "endpoint", "add", name, "--profile", CommandWorld.Profile, "--origin", origin, "--format", "systemone",
                "--auth-header", header, .. more ?? [],
            ]);

    private Task<CommandResult> RemoveAsync(string name, UserAtTerminal user) =>
        _world.RunAsync(user, "endpoint", "rm", name, "--profile", CommandWorld.Profile);
}
