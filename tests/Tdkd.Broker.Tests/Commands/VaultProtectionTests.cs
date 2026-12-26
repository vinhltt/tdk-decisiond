using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>The rules that hold for every command, whatever it does with the vault.</summary>
public sealed class VaultProtectionTests : IDisposable
{
    private readonly CommandWorld _world = new();

    public static TheoryData<string> CommandsThatOpenTheVault { get; } =
    [
        "key add --profile sample-dev --provider openrouter",
        // Windows refuses these options before anything else.
        .. (string[])(OperatingSystem.IsWindows()
            ? []
            : ["key add --profile sample-dev --provider openrouter --source env --key-env SAMPLE_KEY"]),
        "key rm openrouter --profile sample-dev",
        "key list",
        "key compare openrouter --profile sample-dev",
        "endpoint add sample-new --profile sample-dev --origin https://sample.example --format systemone --auth-header x-api-key",
        "endpoint rm sample-gw --profile sample-dev",
        "endpoint list",
        "model allow sample-1 --profile sample-dev --provider openrouter",
        "model rm sample-1 --profile sample-dev --provider openrouter",
        "model list",
        "budget set --profile sample-dev --provider openrouter --requests-per-day 10",
        "profile add sample-new",
        "profile rm sample-dev",
        "profile list",
        "profile set-provider sample-dev openrouter",
        "vault change-passphrase",
    ];

    public static TheoryData<string> OtherCommands { get; } =
    [
        "setup",
        "recover",
        "vault accept-rollback",
        "profile bind . sample-dev",
        "profile set-default sample-dev",
        "profile set-models sample-dev openrouter",
        "rate-limit set --max-parallel 2",
        "rate-limit rm",
    ];

    public static TheoryData<string> CommandsOfTheService { get; } =
    [
        "provision --profile sample-dev --provider openrouter",
        "service install",
        "service uninstall",
        "key list --service",
        "vault accept-rollback --service",
    ];

    public void Dispose() => _world.Dispose();

    [Fact]
    public void The_lists_above_miss_no_command()
    {
        // The status of the service is for everybody and shows nothing from its vault.
        string[] listed =
            [.. CommandsThatOpenTheVault.Concat(OtherCommands).Concat(CommandsOfTheService).Select(row => row.Data), "service status"];

        Assert.All(
            HelpTests.Documented,
            command => Assert.Contains(listed, line => $"{line} ".StartsWith($"{command.Data} ", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(CommandsThatOpenTheVault))]
    [MemberData(nameof(OtherCommands))]
    [MemberData(nameof(CommandsOfTheService))]
    public async Task Without_a_terminal_every_command_refuses_to_run(string commandLine)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "Starting without a terminal is not implemented on this system");

        var result = await _world.RunWithoutTerminalAsync(commandLine.Split(' '));

        Assert.Equal(ExitCodes.NoTerminal, result.ExitCode);
        Assert.Empty(result.StandardOutput);
        Assert.Contains("needs your terminal", result.StandardError);
        Assert.False(Directory.Exists(_world.Paths.DataDirectory));
        Assert.False(File.Exists(_world.Paths.ConfigFile));
    }

    [Fact]
    public async Task A_key_on_standard_input_is_not_taken()
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "Starting without a terminal is not implemented on this system");
        _world.WithProfile();
        var (file, arguments) = BrokerProgram.CommandLine(
            "key", "add", "--profile", CommandWorld.Profile, "--provider", "openrouter");

        var result = await NoControllingTerminal.RunAsync(file, arguments, new ProcessOptions
        {
            Environment = _world.Variables,
            StandardInput = $"{_world.Passphrase.Value}\n{_world.NewSecret().Value}\n",
        });

        Assert.Equal(ExitCodes.NoTerminal, result.ExitCode);
        Assert.Empty(_world.Read(payload => payload.Profiles[0].Bindings));
    }

    [Theory]
    [MemberData(nameof(CommandsThatOpenTheVault))]
    [InlineData("recover")]
    [InlineData("vault accept-rollback")]
    public async Task Without_a_vault_nothing_is_asked_or_created(string commandLine)
    {
        var result = await _world.RunAsync(new UserAtTerminal(), commandLine.Split(' '));

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("tdkd-broker setup", result.Error);
        Assert.False(Directory.Exists(_world.Paths.DataDirectory));
    }

    [Fact]
    public async Task A_wrong_passphrase_has_its_own_exit_code()
    {
        _world.WithProfile();

        var result = await _world.RunAsync(
            new UserAtTerminal().Types(CommandWorld.PassphrasePrompt, _world.NewSecret()), "profile", "add", "sample-new");

        Assert.Equal(ExitCodes.WrongUnlockSecret, result.ExitCode);
        Assert.Single(_world.Read(payload => payload.Profiles));
    }

    [Fact]
    public async Task A_vault_that_another_process_changed_in_the_meantime_is_not_overwritten()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        var key = _world.NewSecret();
        var user = _world.UserWithPassphrase.Types("Key for openai", () =>
        {
            using var other = _world.Store.Open(_world.Passphrase.Bytes);
            other.Payload.Profiles.Add(new VaultProfile { Name = "sample-other" });
            other.Save(other.Payload);
            return key.Value;
        });

        var result = await _world.RunAsync(user, "key", "add", "--profile", CommandWorld.Profile, "--provider", "openai");

        Assert.Equal((ExitCodes.InternalError, ""), (result.ExitCode, result.Output));
        Assert.Contains("Another process changed the vault; run the command again", result.Error);
        Assert.Equal(
            [CommandWorld.Profile, "sample-other"], _world.Read(payload => payload.Profiles.Select(profile => profile.Name).ToList()));
        Assert.Single(_world.Read(payload => payload.Profiles[0].Bindings));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_file_that_cannot_be_read_is_named_with_what_to_do()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.UserName == "root", "File modes do not stop this user");
        _world.WithProfile();
        File.SetUnixFileMode(_world.VaultFile, UnixFileMode.None);

        var result = await _world.RunAsync(_world.UserWithPassphrase, "key", "list");

        Assert.Equal(ExitCodes.InternalError, result.ExitCode);
        Assert.Contains(_world.VaultFile, result.Error);
        Assert.Contains("Check the permissions", result.Error);
        Assert.DoesNotContain("internal error", result.Error);
    }

    [Fact]
    public async Task A_place_where_no_vault_can_be_written_is_named_with_what_to_do()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_world.Paths.DataDirectory)!);
        File.WriteAllText(_world.Paths.DataDirectory, "sample");
        var user = new UserAtTerminal()
            .Answers("Generate", "n").Types("New passphrase", _world.Passphrase).Types("again", _world.Passphrase)
            .Answers("recovery key", "n");

        var result = await _world.RunAsync(user, "setup");

        Assert.Equal(ExitCodes.InternalError, result.ExitCode);
        Assert.Contains(_world.Paths.DataDirectory, result.Error);
        Assert.DoesNotContain("internal error", result.Error);
    }

    [Fact]
    public void A_failed_connection_is_not_described_as_a_file_problem()
    {
        var connection = BrokerFailure.Describe(new HttpIOException(HttpRequestError.Unknown, "sample detail"));
        var terminal = BrokerFailure.Describe(
            new IOException("The terminal failed: sample", new System.ComponentModel.Win32Exception(5)));

        Assert.Equal((ExitCodes.InternalError, "internal error: HttpIOException"), connection);
        Assert.Equal((ExitCodes.InternalError, "The terminal failed: sample"), terminal);
    }
}

/// <summary>A vault that was replaced by an older copy of itself.</summary>
public sealed class RollbackTests : IClassFixture<RollbackTests.OlderVault>
{
    private readonly OlderVault _vault;

    public RollbackTests(OlderVault vault) => _vault = vault;

    [Theory]
    [MemberData(nameof(VaultProtectionTests.CommandsThatOpenTheVault), MemberType = typeof(VaultProtectionTests))]
    public async Task Every_command_stops_at_an_older_vault(string commandLine)
    {
        var world = _vault.World;

        var result = await world.RunAsync(world.UserWithPassphrase, commandLine.Split(' '));

        Assert.Equal((ExitCodes.VaultRollback, ""), (result.ExitCode, result.Output));
        Assert.Contains("tdkd-broker vault accept-rollback", result.Error);
        Assert.Equal(_vault.Content, File.ReadAllBytes(world.VaultFile));
    }

    [Fact]
    public async Task The_recovery_key_does_not_get_around_the_check()
    {
        var world = _vault.World;

        var result = await world.RunAsync(new UserAtTerminal().Types("Recovery key: ", () => world.RecoveryKey), "recover");

        Assert.Equal(ExitCodes.VaultRollback, result.ExitCode);
        Assert.Equal(_vault.Content, File.ReadAllBytes(world.VaultFile));
    }

    [Fact]
    public async Task Accepting_shows_both_numbers_and_needs_a_yes()
    {
        using var vault = new OlderVault();
        var world = vault.World;

        var declined = await world.RunAsync(world.UserWithPassphrase.Answers("[y/N]", ""), "vault", "accept-rollback");
        var still = await world.RunAsync(world.UserWithPassphrase, "key", "list");
        var accepted = await world.RunAsync(world.UserWithPassphrase.Answers("[y/N]", "yes"), "vault", "accept-rollback");
        var again = await world.RunAsync(world.UserWithPassphrase, "vault", "accept-rollback");
        var usable = await world.RunAsync(world.UserWithPassphrase, "key", "list");

        Assert.Contains("number 2, but this machine has already seen number 3", declined.User.Screen);
        Assert.Equal(ExitCodes.InvalidUsage, declined.ExitCode);
        Assert.Contains("nothing was changed", declined.Error);
        Assert.Equal(ExitCodes.VaultRollback, still.ExitCode);
        Assert.Equal((ExitCodes.Success, "Accepted the vault with number 2."), (accepted.ExitCode, accepted.Output.Trim()));
        Assert.Equal(ExitCodes.Success, again.ExitCode);
        Assert.Contains("nothing to accept", again.Output);
        Assert.Equal(ExitCodes.Success, usable.ExitCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Accepting_works_in_a_terminal(bool redirect)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");
        using var vault = new OlderVault();

        var (exitCode, output) = await vault.World.RunInTerminalAsync(
            redirect, [vault.World.TypePassphrase(), PtyStep.TypeText("[y/N] ", "y\n")], "vault", "accept-rollback");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("Accepted the vault with number 2.", output);
    }

    public sealed class OlderVault : IDisposable
    {
        public OlderVault()
        {
            World.WithProfile(
                CommandWorld.Provider("openrouter", World.NewSecret()), CommandWorld.Endpoint("sample-gw", World.NewSecret()));
            Content = File.ReadAllBytes(World.VaultFile);
            using (var session = World.Store.Open(World.Passphrase.Bytes))
            {
                session.Save(session.Payload);
            }

            File.WriteAllBytes(World.VaultFile, Content);
        }

        internal CommandWorld World { get; } = new();

        public byte[] Content { get; }

        public void Dispose() => World.Dispose();
    }
}
