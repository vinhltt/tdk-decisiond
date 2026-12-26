using Tdkd.Client.Protection;
using Tdkd.Client.Tests.Transport;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Commands;

public sealed class StatusCommandTests : IDisposable
{
    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task Shows_the_whole_state_of_an_unlocked_broker()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(
            FakeBroker.ProfileWith(
                "sample-dev",
                FakeBroker.Binding(ProviderNames.OpenRouter),
                FakeBroker.Binding("sample-endpoint", WireFormat.OpenAiDecisions) with { KeySource = KeySourceKind.Env }),
            FakeBroker.ProfileWith("sample-other")) with
        {
            ExpiresAt = new DateTimeOffset(2026, 1, 2, 10, 30, 0, TimeSpan.FromHours(7)),
        };
        _client.WriteProjectFile("""{"profile":"sample-dev"}""");
        _client.WriteConfig(
            """
            {
              "local_endpoints": [
                {"name":"sample-local","origin":"http://127.0.0.1:1","format":"systemone"},
                {"name":"openrouter","origin":"http://127.0.0.1:2","format":"systemone"}
              ],
              "rate_limits": {"requests_per_minute":0},
              "providers": {
                "openrouter": {"rate_limits":{"requests_per_minute":20}},
                "sample-local": {"rate_limits":{"max_parallel":8}}
              },
              "profiles": {"sample-dev":{"providers":{"openrouter":{"rate_limits":{"max_parallel":4}}}}}
            }
            """);
        _client.Host = new HostFacts { Groups = ["lxd", "sudo"] };
        _client.NewerVersion = "9.9.9";

        var result = _client.Run("status");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        var projectFile = Path.Combine(_client.WorkingDirectory, ".agents", ".tdkd.json");
        var ofSystem = OperatingSystem.IsWindows()
            ? "\n  warning: programs of this user cannot simply read the broker's memory, but L1 is no boundary against a program that "
                + "targets the broker"
            : OperatingSystem.IsMacOS()
            ? "\n  warning: on macOS a program of this user that is allowed to debug others may be able to read the broker's memory, "
                + "so L1 is no boundary against a program that targets the broker"
            : "";
        Assert.Equal(
            $"""
            tdkd {ClientVersion.Current}
            update: version 9.9.9 is available; ask the user to run 'tdkd-broker update' in their own terminal
            broker: unlocked, version 1.2.3, locks itself at 2026-01-02 03:30 UTC
            protection: L1, the broker runs as your own user
              warning: this user is in the group lxd, which gives root access without a password. Root can read the memory of the broker, so L2 is not effective on this machine
              warning: this user can use sudo through the group sudo, so L2 is effective only while sudo asks for a password{ofSystem}
            selected profile: sample-dev, from {projectFile}
            unlocked profiles:
              sample-dev
                openrouter (default): provider, https://upstream.example, key source local-vault, used today: 3 of 200 requests, 900 input tokens
                  batch limits: 4 at a time (profile), 20 requests per minute (provider)
                sample-endpoint: endpoint, openai-decisions, https://upstream.example, key source env, used today: 3 of 200 requests, 900 input tokens
                  batch limits: 2 at a time (default), no limit per minute (root)
              sample-other
            built-in providers: typesafe, openrouter, openai, gemini, vercel-ai-gateway, cloudflare
            local endpoint: sample-local, systemone, http://127.0.0.1:1, no key
              batch limits: 8 at a time (provider), no limit per minute (root)
            local endpoint: openrouter, systemone, http://127.0.0.1:2, no key; ignored, because the name belongs to a provider
            """,
            result.Output.ReplaceLineEndings("\n").TrimEnd());
    }

    [Fact]
    public void A_locked_broker_is_a_state_and_not_a_failure()
    {
        _client.Host = new HostFacts { Groups = ["docker"] };

        var result = _client.Run("status");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Contains("broker: locked or not running. Ask the user to run 'tdkd-broker unlock' in their own terminal", result.Output);
        Assert.Contains("protection: none active", result.Output);
        Assert.Contains("docker", result.Output);
        Assert.Contains("selected profile: none", result.Output);
    }

    [Fact]
    public async Task A_selected_profile_that_is_not_unlocked_is_pointed_out()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var result = _client.Run("status", "--profile", "sample-other");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("selected profile: sample-other, from --profile; not unlocked. Ask the user to run", result.Output);
    }

    [Fact]
    public async Task The_list_of_models_is_shown_with_its_problems_while_the_broker_can_tell_them()
    {
        _client.WriteConfig("""{"default_profile":"sample-dev","model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample/model-1"},{"provider":"openrouter"},{"provider":"openrouter","model":"typesafe/jev-1.16"},{"provider":"gemini","model":"sample-model-2"}]}]}""");
        var ofLocked = _client.Run("status");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev",
            FakeBroker.Binding(ProviderNames.OpenRouter) with { AllowedModels = ["typesafe/jev-1.16", "sample/model-3"] },
            FakeBroker.Binding(ProviderNames.TypeSafe)));
        var ofUnlocked = _client.Run("status");
        var ofOther = _client.Run("status", "--profile", "sample-other");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (ofLocked.ExitCode, ofUnlocked.ExitCode));
        Assert.Contains(
            """
            models of sample-dev, in the order to ask:
              1. openrouter/sample/model-1
              2. openrouter, default model
              3. openrouter/typesafe/jev-1.16
              4. gemini/sample-model-2
            built-in providers:
            """.ReplaceLineEndings("\n"),
            ofLocked.Output.ReplaceLineEndings("\n"));
        Assert.Contains(
            """
            models of sample-dev, in the order to ask:
              1. openrouter/sample/model-1; skipped: model_not_allowed
              2. openrouter, default model typesafe/jev-1.16
              3. openrouter/typesafe/jev-1.16; skipped: duplicate
              4. gemini/sample-model-2; skipped: provider_not_available
            built-in providers:
            """.ReplaceLineEndings("\n"),
            ofUnlocked.Output.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("in the order to ask", ofOther.Output);
    }

    [Fact]
    public async Task A_selected_profile_that_the_service_does_not_have_is_not_to_be_unlocked()
    {
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        _client.UseService();

        var result = _client.Run("status", "--profile", "sample-other");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var line = result.Output.Split('\n').Single(line => line.StartsWith("selected profile: ", StringComparison.Ordinal));
        Assert.StartsWith("selected profile: sample-other, from --profile; not in the vault of the broker service. ", line);
        Assert.Contains(
            ServicePaths.AdministratorCommandFor(_client.User.Os, "provision --profile sample-other --provider"), line);
        Assert.DoesNotContain("unlock", line);
    }

    /// <summary>Only an administrator can replace the programs of the service.</summary>
    [Fact]
    public async Task A_newer_version_is_installed_with_the_command_for_the_broker_that_answers()
    {
        _client.NewerVersion = "9.9.9";
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        var ofUser = UpdateLine();
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        _client.UseService();
        var ofService = UpdateLine();

        Assert.Equal(
            "update: version 9.9.9 is available; ask the user to run 'tdkd-broker update' in their own terminal", ofUser);
        Assert.Equal(
            $"update: version 9.9.9 is available; ask the user to run "
            + $"'{ServicePaths.AdministratorCommandFor(_client.User.Os, "update")}' in "
            + Guidance.AdministratorTerminal(_client.User.Os),
            ofService);

        string UpdateLine() => _client.Run("status").Output.ReplaceLineEndings("\n").Split('\n')
            .Single(line => line.StartsWith("update: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_level_comes_from_the_listener_and_not_from_what_it_claims()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = broker.Status with { Protection = ProtectionLevel.L2 };

        Assert.Contains("protection: L1", _client.Run("status").Output);
    }

    [Fact]
    public async Task The_service_is_reported_as_L2()
    {
        await using var broker = await FakeBroker.StartAsync(_client.ServiceSocket);
        _client.Addresses = [new BrokerAddress(ProtectionLevel.L2, BrokerTransport.UnixSocket, _client.ServiceSocket)];
        _client.Trust = new BrokerTrust(ClientHarness.CurrentUser, serviceUser: ClientHarness.CurrentUser);

        Assert.Contains("protection: L2", _client.Run("status").Output);
    }

    [Theory]
    [InlineData("""{"profile":"sample-dev","endpoint":"x"}""")]
    [InlineData("not json")]
    public void An_invalid_project_file_fails_after_the_rest_was_shown(string json)
    {
        _client.WriteProjectFile(json);
        _client.Host = new HostFacts { Groups = ["lxd"] };

        var result = _client.Run("status");

        Assert.Equal(ExitCodes.ProfileInvalid, result.ExitCode);
        Assert.Contains("lxd", result.Output);
        Assert.Contains(".tdkd.json is invalid", result.Error);
    }

    [Fact]
    public async Task A_broker_of_another_version_or_another_user_is_a_failure()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        broker.ProtocolVersion = "2";
        Assert.Equal(ExitCodes.ProtocolMismatch, _client.Run("status").ExitCode);

        _client.Trust = new BrokerTrust(ClientHarness.CurrentUser + 1, serviceUser: null);
        Assert.Equal(ExitCodes.BrokerLocked, _client.Run("status").ExitCode);
    }

    [Theory]
    [InlineData(true, "administrator")]
    [InlineData(false, "standard")]
    public void A_Windows_account_is_named_by_its_kind(bool isAdministrator, string expected)
    {
        _client.Host = new HostFacts { IsWindowsAdministrator = isAdministrator };

        Assert.Contains($"  account: {expected}", _client.Run("status").Output);
    }

    [Fact]
    public async Task Values_of_the_vault_files_never_appear_because_they_are_never_read()
    {
        var sentinel = SentinelKey.Create();
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        var data = Tdkd.Contracts.Configuration.TdkdPaths.For(_client.User).DataDirectory;
        ClientHarness.WriteFile(Path.Combine(data, "vault.age"), sentinel.Value);
        ClientHarness.WriteFile(Path.Combine(data, "identity.age"), sentinel.Value);

        var result = _client.Run("status");

        Assert.False(sentinel.IsIn(result.Output + result.Error), "A broker file was shown");
    }
}
