using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>Commands for the broker service and its vault, on a system that only pretends to have one.</summary>
public sealed class ServiceCommandTests : IDisposable
{
    private const string OpenRouter = ProviderNames.OpenRouter;
    private const string HttpQuestion = "Use the key over http all the same? [y/N]";

    private readonly CommandWorld _world = new();

    /// <summary>Not "profile add", which creates the vault, and not what the service does not offer.</summary>
    public static TheoryData<string> CommandsThatNeedAVault { get; } =
    [
        .. VaultProtectionTests.CommandsThatOpenTheVault.Select(row => row.Data).Where(commandLine =>
            commandLine is not "vault change-passphrase" && !commandLine.StartsWith("profile add ", StringComparison.Ordinal)
                && !commandLine.Contains("--source env", StringComparison.Ordinal)),
    ];

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task The_first_key_creates_the_vault_and_the_profile_and_starts_the_service()
    {
        _world.Service.Installed();
        var key = _world.NewSecret();

        var result = await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", key));

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal(["store identity", "restart"], _world.Service.Actions);
        Assert.Contains("The broker service was started again", result.Output);
        Assert.Contains($"tdkd-broker profile set-default {CommandWorld.Profile}", result.Output);
        Assert.Contains(Administrator($"profile set-provider {CommandWorld.Profile} <name> --service"), result.Output);
        Assert.DoesNotContain("unlock", result.Output);
        Assert.True(_world.Service.Read(payload =>
            payload.FindProfile(CommandWorld.Profile)!.FindBinding(OpenRouter)!.Key is StoredKey stored
            && stored.Value.Span.SequenceEqual(key.Bytes)));
        Assert.Null(_world.Service.Read(payload => payload.RecoveryRecipient));
    }

    [Fact]
    public async Task The_next_key_goes_into_the_same_vault()
    {
        _world.Service.Installed();
        await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));
        _world.Service.Actions.Clear();

        var result = await _world.RunAsync(
            new UserAtTerminal().Types("Key for openai", _world.NewSecret()),
            "provision", "--profile", CommandWorld.Profile, "--provider", "openai");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(["restart"], _world.Service.Actions);
        Assert.Equal(
            [OpenRouter, "openai"],
            _world.Service.Read(payload => payload.Profiles.Single().Bindings.Select(binding => binding.Name).ToList()));
    }

    [Fact]
    public async Task Provisioning_leaves_the_vault_and_the_settings_of_the_administrator_alone()
    {
        _world.Service.Installed();

        await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));

        Assert.False(File.Exists(_world.VaultFile));
        Assert.False(File.Exists(_world.Paths.ConfigFile));
    }

    [Fact]
    public async Task A_canceled_prompt_stores_nothing_and_the_next_try_works()
    {
        _world.Service.Installed();

        var canceled = await ProvisionAsync(new UserAtTerminal().LeavesAt($"Key for {OpenRouter}", isHidden: true));
        var profiles = _world.Service.Read(payload => payload.Profiles.Count);
        var repeated = await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));

        Assert.Equal((ExitCodes.InvalidUsage, 0), (canceled.ExitCode, profiles));
        Assert.Equal(ExitCodes.Success, repeated.ExitCode);
    }

    [Fact]
    public async Task A_vault_whose_identity_could_not_be_stored_is_removed_again()
    {
        _world.Service.Installed().Failure = new CommandException("sample failure");

        var result = await ProvisionAsync(new UserAtTerminal());

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("sample failure", result.Error);
        Assert.False(_world.Service.HasVault);
    }

    [Fact]
    public async Task An_administrator_learns_when_the_machine_cannot_encrypt_the_identity()
    {
        _world.Service.Installed().StoredWith = IdentityProtection.FilePermissions;

        var result = await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));

        Assert.Contains("cannot encrypt", result.User.Prose);
    }

    [Theory]
    [InlineData("provision --profile sample-dev --provider openrouter")]
    [InlineData("key list --service")]
    [InlineData("profile add sample-new --service")]
    [InlineData("service install")]
    [InlineData("service uninstall")]
    public async Task Only_an_administrator_changes_the_service(string commandLine)
    {
        _world.Service.Installed().IsAdministrator = false;

        var result = await _world.RunAsync(new UserAtTerminal(), commandLine.Split(' '));

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains("administrator", result.Error);
        Assert.Empty(_world.Service.Actions);
        Assert.False(_world.Service.HasVault);
    }

    /// <summary>First of all, so that nobody is told to give more rights to a program that should not have them.</summary>
    [Theory]
    [InlineData("provision --profile sample-dev --provider openrouter")]
    [InlineData("key list --service")]
    [InlineData("service install")]
    [InlineData("service uninstall")]
    public async Task A_program_that_is_not_trusted_hears_that_before_anything_else(string commandLine)
    {
        _world.Service.TrustedProgram = "sample";
        _world.Service.IsAdministrator = false;

        var result = await _world.RunAsync(new UserAtTerminal(), commandLine.Split(' '));

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains("sample distrusts /usr/local/bin/tdkd-broker", result.Error);
        Assert.DoesNotContain("administrator", result.Error);
        Assert.Empty(_world.Service.Actions);
    }

    [Theory]
    [InlineData("provision --profile sample-dev --provider openrouter")]
    [InlineData("key list --service")]
    public async Task Without_the_service_the_command_says_how_to_install_it(string commandLine)
    {
        var result = await _world.RunAsync(new UserAtTerminal(), commandLine.Split(' '));

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains(Administrator("service install"), result.Error);
    }

    [Theory]
    [MemberData(nameof(CommandsThatNeedAVault))]
    public async Task Without_a_vault_a_command_says_how_to_create_it(string commandLine)
    {
        _world.Service.Installed();

        var result = await _world.RunAsync(new UserAtTerminal(), [.. commandLine.Split(' '), "--service"]);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains(Administrator("provision"), result.Error);
        Assert.False(_world.Service.HasVault);
    }

    [Fact]
    public async Task The_known_commands_change_the_vault_of_the_service_and_restart_it()
    {
        _world.Service.Installed();
        await RunAsync("profile add sample-dev");
        await RunAsync(
            "endpoint add sample-gw --profile sample-dev --origin https://sample.example --format systemone --auth-header x-api-key",
            new UserAtTerminal().Types("Key for sample-gw", _world.NewSecret()));
        await RunAsync("budget set --profile sample-dev --provider sample-gw --requests-per-day 7");
        await RunAsync("model allow sample-1 --profile sample-dev --provider sample-gw");
        await RunAsync(
            "key add --profile sample-dev --provider openrouter",
            new UserAtTerminal().Types("Key for openrouter", _world.NewSecret()));
        await RunAsync("profile set-provider sample-dev openrouter");

        Assert.Equal(["store identity", .. Enumerable.Repeat("restart", 6)], _world.Service.Actions);
        Assert.Equal(("openrouter", 7L, "sample-1"), _world.Service.Read(payload =>
        {
            var profile = payload.Profiles.Single();
            var endpoint = profile.FindBinding("sample-gw")!;
            return (profile.DefaultBinding!, endpoint.Budget.RequestsPerDay!.Value, endpoint.AllowedModels!.Single());
        }));
        Assert.False(File.Exists(_world.Paths.ConfigFile));

        async Task RunAsync(string commandLine, UserAtTerminal? user = null)
        {
            var result = await _world.RunAsync(user ?? new UserAtTerminal(), [.. commandLine.Split(' '), "--service"]);
            Assert.True(result.ExitCode == ExitCodes.Success, result.Everything);
            Assert.DoesNotContain("tdkd-broker unlock", result.Output);
        }
    }

    /// <summary>Every user of the machine can take a port, also from a program that the service sends keys to.</summary>
    [Theory]
    [InlineData("key add --service")]
    [InlineData("provision")]
    public async Task The_service_gets_a_key_for_an_http_endpoint_only_after_a_yes(string command)
    {
        _world.Service.Installed();
        await _world.RunAsync(new UserAtTerminal(), "profile", "add", CommandWorld.Profile, "--service");
        await _world.RunAsync(
            new UserAtTerminal().Types("Enter for none", () => ""),
            "endpoint", "add", "sample-local", "--profile", CommandWorld.Profile, "--origin", "http://127.0.0.1:8080",
            "--format", "systemone", "--auth-header", "x-api-key", "--service");

        var declined = await AddAsync(new UserAtTerminal().Answers(HttpQuestion, ""));
        var keptEmpty = HasKey();
        var added = await AddAsync(
            new UserAtTerminal().Answers(HttpQuestion, "y").Types("Key for sample-local", _world.NewSecret()));

        Assert.Equal((ExitCodes.InvalidUsage, false), (declined.ExitCode, keptEmpty));
        Assert.Equal((ExitCodes.Success, true), (added.ExitCode, HasKey()));

        Task<CommandResult> AddAsync(UserAtTerminal user) => _world.RunAsync(
            user, [.. command.Split(' '), "--profile", CommandWorld.Profile, "--provider", "sample-local"]);

        bool HasKey() => _world.Service.Read(payload => payload.Profiles[0].Bindings[0].Key is not null);
    }

    [Fact]
    public async Task Looking_at_the_vault_does_not_restart_the_service()
    {
        _world.Service.Installed();
        await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));
        _world.Service.Actions.Clear();

        var keys = await _world.RunAsync(new UserAtTerminal(), "key", "list", "--service");
        var profiles = await _world.RunAsync(new UserAtTerminal(), "profile", "list", "--service");

        Assert.Contains(OpenRouter, keys.Output);
        Assert.Matches(@"PROFILE\s+PROVIDERS", profiles.Output);
        Assert.Empty(_world.Service.Actions);
    }

    [Theory]
    [InlineData("env --key-env SAMPLE_KEY")]
    [InlineData("exec")]
    public async Task The_service_takes_keys_from_nowhere_but_its_vault(string source)
    {
        _world.Service.Installed();

        var result = await _world.RunAsync(
            new UserAtTerminal(),
            [
                "key", "add", "--service", "--profile", CommandWorld.Profile, "--provider", OpenRouter, "--source",
                .. source.Split(' '),
            ]);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("only from its own vault", result.Error);
        Assert.False(_world.Service.HasVault);
    }

    [Fact]
    public async Task A_service_that_does_not_start_again_is_an_error_and_the_change_stays()
    {
        _world.Service.Installed();
        await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));
        _world.Service.Failure = new CommandException("sample failure", ExitCodes.InternalError);

        var result = await _world.RunAsync(new UserAtTerminal(), "profile", "add", "sample-new", "--service");

        Assert.Equal(ExitCodes.InternalError, result.ExitCode);
        Assert.Contains("sample failure", result.Error);
        Assert.Contains("Added profile sample-new", result.Output);
        Assert.Equal(2, _world.Service.Read(payload => payload.Profiles.Count));
    }

    [Fact]
    public async Task An_older_vault_of_the_service_is_refused_until_an_administrator_accepts_it()
    {
        _world.Service.Installed();
        await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));
        var older = File.ReadAllBytes(_world.Service.VaultFile);
        await _world.RunAsync(new UserAtTerminal(), "profile", "add", "sample-new", "--service");
        File.WriteAllBytes(_world.Service.VaultFile, older);
        _world.Service.Actions.Clear();

        var refused = await _world.RunAsync(new UserAtTerminal(), "key", "list", "--service");
        var accepted = await _world.RunAsync(
            new UserAtTerminal().Answers("[y/N]", "y"), "vault", "accept-rollback", "--service");
        var usable = await _world.RunAsync(new UserAtTerminal(), "key", "list", "--service");

        Assert.Equal(ExitCodes.VaultRollback, refused.ExitCode);
        Assert.Contains(Administrator("vault accept-rollback --service"), refused.Error);
        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (accepted.ExitCode, usable.ExitCode));
        Assert.Equal(["restart"], _world.Service.Actions);
    }

    [Fact]
    public async Task Installing_names_the_users_and_the_next_step()
    {
        var result = await _world.RunAsync(
            new UserAtTerminal(), "service", "install", "--user", "sample", "--user", "sample-other");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal(["install /usr/local/bin/tdkd-broker [sample, sample-other]"], _world.Service.Actions);
        Assert.Contains("Users who may use it: sample", result.Output);
        Assert.Contains(Administrator("provision"), result.Output);
    }

    [Theory]
    [InlineData("", "kept", "is still in")]
    [InlineData("n", "kept", "is still in")]
    [InlineData("y", "deleted", "is deleted")]
    public async Task Uninstalling_keeps_the_vault_unless_the_user_says_otherwise(string answer, string outcome, string message)
    {
        _world.Service.Installed();
        await ProvisionAsync(new UserAtTerminal().Types($"Key for {OpenRouter}", _world.NewSecret()));
        _world.Service.Actions.Clear();

        var result = await _world.RunAsync(new UserAtTerminal().Answers("[y/N]", answer), "service", "uninstall");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([$"uninstall, vault {outcome}"], _world.Service.Actions);
        Assert.Contains(message, result.Output);
    }

    [Fact]
    public async Task Uninstalling_without_a_vault_asks_nothing()
    {
        _world.Service.Installed();

        var result = await _world.RunAsync(new UserAtTerminal(), "service", "uninstall");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain("vault", result.Output);
    }

    [Fact]
    public async Task The_status_is_for_everybody()
    {
        _world.Service.IsAdministrator = false;
        var missing = await _world.RunAsync(new UserAtTerminal(), "service", "status");
        _world.Service.Installed();
        var empty = await _world.RunAsync(new UserAtTerminal(), "service", "status");
        _world.Service.State = _world.Service.State with { HasFailed = true, Identity = IdentityProtection.Encrypted };
        var failed = await _world.RunAsync(new UserAtTerminal(), "service", "status");
        _world.Service.State = _world.Service.State with { HasFailed = false, IsRunning = true };
        var running = await _world.RunAsync(new UserAtTerminal(), "service", "status");

        Assert.All([missing, empty, failed, running], result => Assert.Equal(ExitCodes.Success, result.ExitCode));
        Assert.Contains("not installed", missing.Output);
        Assert.Contains(Administrator("provision"), empty.Output);
        Assert.Matches(@"Running:\s+no, it failed", failed.Output);
        Assert.Contains("sample-log", failed.Output);
        Assert.Matches(@"Running:\s+yes", running.Output);
        Assert.Matches(@"Users:\s+sample", running.Output);
    }

    [Fact]
    public async Task The_status_says_when_others_can_read_what_opens_the_vault()
    {
        _world.Service.Installed();
        _world.Service.State = _world.Service.State with { IsRunning = true, Identity = IdentityProtection.FilePermissions };
        var closed = await _world.RunAsync(new UserAtTerminal(), "service", "status");
        _world.Service.State = _world.Service.State with { Exposure = new IdentityExposure("/sample/data", "sample-remedy") };
        var open = await _world.RunAsync(new UserAtTerminal(), "service", "status");

        Assert.Contains("only the service can read", closed.Output);
        Assert.DoesNotContain("warning", closed.Output);
        Assert.Equal(ExitCodes.Success, open.ExitCode);
        Assert.DoesNotContain("only the service can read", open.Output);
        Assert.Contains("others can read", open.Output);
        Assert.Contains("can read /sample/data", open.Output);
        Assert.Contains("replace them at their providers", open.Output);
        Assert.Contains("  sample-remedy", open.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_status_says_when_it_cannot_tell_who_can_read_what_opens_the_vault(bool isAdministrator)
    {
        _world.Service.Installed();
        _world.Service.IsAdministrator = isAdministrator;
        _world.Service.State = _world.Service.State with
        {
            IsRunning = true, Identity = IdentityProtection.FilePermissions, NotExamined = "sample reason",
        };

        var shown = await _world.RunAsync(new UserAtTerminal(), "service", "status");

        Assert.Equal(ExitCodes.Success, shown.ExitCode);
        Assert.Matches(@"Running:\s+yes", shown.Output);
        Assert.Contains("could not be examined", shown.Output);
        Assert.Contains("sample reason", shown.Output);
        Assert.DoesNotContain("only the service can read", shown.Output);
        Assert.DoesNotContain("warning", shown.Output);
        Assert.Equal(!isAdministrator, shown.Output.Contains(Administrator("service status"), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "sample reason")]
    [InlineData(true, null)]
    public async Task The_status_does_not_say_nobody_when_the_list_of_users_cannot_be_read(bool isAdministrator, string? alsoUnknown)
    {
        _world.Service.Installed();
        _world.Service.IsAdministrator = isAdministrator;
        _world.Service.State = _world.Service.State with { Users = [], IsRunning = true, Identity = IdentityProtection.Encrypted };
        var empty = await _world.RunAsync(new UserAtTerminal(), "service", "status");
        _world.Service.State = _world.Service.State with { UsersNotRead = "sample list is closed", NotExamined = alsoUnknown };
        var unknown = await _world.RunAsync(new UserAtTerminal(), "service", "status");

        Assert.Matches(@"Users:\s+nobody", empty.Output);
        Assert.DoesNotContain(Administrator("service status"), empty.Output);
        Assert.Equal(ExitCodes.Success, unknown.ExitCode);
        Assert.Matches(@"Users:\s+not known", unknown.Output);
        Assert.DoesNotContain("nobody", unknown.Output);
        Assert.Contains("sample list is closed", unknown.Output);

        // Once, also when there is more that this account may not see.
        Assert.Equal(isAdministrator ? 1 : 2, unknown.Output.Split(Administrator("service status")).Length);
    }

    /// <summary>With sudo in front where there is one.</summary>
    private static string Administrator(string command) => ServicePlatform.AdministratorCommand(command);

    private Task<CommandResult> ProvisionAsync(UserAtTerminal user) =>
        _world.RunAsync(user, "provision", "--profile", CommandWorld.Profile, "--provider", OpenRouter);
}
