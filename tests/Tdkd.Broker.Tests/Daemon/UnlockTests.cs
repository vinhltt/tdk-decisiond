using System.CommandLine;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

public sealed class UnlockTests
{
    private const string SocketsOnly = "This is about the file of a socket, which a pipe does not have";

    private static readonly UnlockOptions NoOptions = new([], false, []);

    public UnlockTests() => BrokerWorld.RequireSystem();

    [Fact]
    public async Task The_user_sees_where_each_key_may_go_before_the_broker_serves()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(world.ProfileFor("https://sample.example:8443", caPem: Authority(), budget: new BudgetLimit(20, 5000)));

        var broker = await world.UnlockAsync(vault);

        Assert.Equal(PassphraseIdentitySource.Prompt, broker.Terminal.Shown[0]);
        Assert.Contains("Profile sample-dev (default: sample-gw)", broker.Terminal.Shown);
        Assert.Contains(
            "  sample-gw  https://sample.example:8443  key from the vault  20 requests and 5000 input tokens per day",
            broker.Terminal.Shown);
        Assert.StartsWith("Unlocked 1 profile(s). The keys are wiped at ", broker.Terminal.Shown[^1]);
        Assert.Equal(4, broker.Terminal.Shown.Count);
        Assert.False(world.Key.IsIn(broker.Terminal.Screen));
        Assert.False(world.Passphrase.IsIn(broker.Terminal.Screen));
        Assert.DoesNotContain("0000", broker.Terminal.Screen);
    }

    [Fact]
    public async Task A_second_unlock_keeps_the_running_profiles_and_their_budget_and_replaces_the_broker()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, """{"usage":{"input_tokens":4}}""");
        await using var world = new BrokerWorld();
        var vault = world.Vault(() =>
        [
            world.ProfileFor(upstream.Origin, budget: new BudgetLimit(3, null)),
            world.ProfileFor(upstream.Origin, name: "sample-work"),
        ]);
        var first = await world.UnlockAsync(vault, new UnlockOptions([BrokerWorld.Profile], false, []));
        await first.ForwardAsync();
        await first.ForwardAsync();

        var second = await world.UnlockAsync(
            vault, new UnlockOptions(["sample-work"], false, []), terminal: new ScriptedTerminal(world.Passphrase) { Answer = "y" });

        Assert.Equal(ExitCodes.Success, await first.Run);
        var status = await second.StatusAsync();
        Assert.Equal(["sample-dev", "sample-work"], status.Profiles.Select(profile => profile.Name).Order());
        var kept = status.Profiles.Single(profile => profile.Name == BrokerWorld.Profile).Bindings[0].Budget;
        Assert.Equal((2, 8), (kept.RequestsUsed, kept.InputTokensUsed));
        Assert.Contains(second.Terminal.Shown, line => line.Contains("reports these other profiles as unlocked: sample-dev."));
        Assert.Equal(2, vault.TimesOpened);

        Assert.Equal(200, (await second.ForwardAsync(profile: "sample-work")).Status);
        Assert.Equal(200, (await second.ForwardAsync()).Status);
        Assert.Equal(BrokerErrorCodes.BudgetExhausted, (await second.ForwardAsync()).Error);
        Assert.True(world.IsAddressTaken, "The first broker removed the socket of the second");
        Assert.Equal(
            ["forward", "forward", "forward", "forward", "forward", "started", "started", "stopped"],
            world.AuditEntries.Select(entry => entry.GetProperty("event").GetString()).Order());
    }

    [Fact]
    public async Task An_audit_log_that_is_a_link_stops_unlock()
    {
        await using var world = new BrokerWorld();
        using var elsewhere = new TemporaryDirectory();
        var target = elsewhere.PathOf("sample.txt");
        File.WriteAllText(target, "sample\n");
        Directory.CreateDirectory(Path.GetDirectoryName(world.AuditFile)!);
        File.CreateSymbolicLink(world.AuditFile, target);

        var exception = await Assert.ThrowsAsync<UnlockRefusedException>(
            () => world.UnlockAsync(world.Vault(world.ProfileFor("http://127.0.0.1:9"))));

        Assert.Equal(ExitCodes.InternalError, exception.ExitCode);
        Assert.Equal("sample\n", File.ReadAllText(target));
        Assert.False(world.IsAddressTaken);
    }

    [Fact]
    public async Task A_second_unlock_without_options_renews_what_is_unlocked()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(() =>
        [
            world.ProfileFor("http://127.0.0.1:9"),
            world.ProfileFor("http://127.0.0.1:9", name: "sample-work"),
        ]);
        var first = await world.UnlockAsync(vault, new UnlockOptions(["sample-work"], false, []));

        var second = await world.UnlockAsync(vault, terminal: new ScriptedTerminal(world.Passphrase) { Answer = "yes" });

        await first.Run;
        Assert.Equal(["sample-work"], (await second.StatusAsync()).Profiles.Select(profile => profile.Name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("n")]
    [InlineData("sample")]
    public async Task A_profile_that_only_the_listener_reports_stays_locked_unless_the_user_agrees(string answer)
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(() =>
        [
            world.ProfileFor("http://127.0.0.1:9"),
            world.ProfileFor("http://127.0.0.1:9", name: "sample-work"),
        ]);
        var first = await world.UnlockAsync(vault, new UnlockOptions([], true, []));

        var second = await world.UnlockAsync(
            vault,
            new UnlockOptions([BrokerWorld.Profile], false, []),
            terminal: new ScriptedTerminal(world.Passphrase) { Answer = answer });

        await first.Run;
        Assert.Equal([BrokerWorld.Profile], (await second.StatusAsync()).Profiles.Select(profile => profile.Name));
        Assert.Equal(BrokerErrorCodes.ProfileNotUnlocked, (await second.ForwardAsync(profile: "sample-work")).Error);
    }

    [Fact]
    public async Task A_profile_the_running_broker_reports_is_ignored_unless_the_vault_has_it()
    {
        await using var world = new BrokerWorld();
        var both = world.Vault(() =>
        [
            world.ProfileFor("http://127.0.0.1:9"),
            world.ProfileFor("http://127.0.0.1:9", name: "sample-old"),
        ]);
        var first = await world.UnlockAsync(both, new UnlockOptions([], true, []));
        var without = world.Vault(() => [world.ProfileFor("http://127.0.0.1:9")]);

        var second = await world.UnlockAsync(without, new UnlockOptions([BrokerWorld.Profile], false, []));

        await first.Run;
        Assert.Equal([BrokerWorld.Profile], (await second.StatusAsync()).Profiles.Select(profile => profile.Name));
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}")]
    [InlineData("HTTP/1.1 200 OK\r\nX-Tdkd-Protocol: 1\r\nContent-Length: 4\r\nConnection: close\r\n\r\nnull")]
    [InlineData("HTTP/1.1 200 OK\r\nX-Tdkd-Protocol: 1\r\nContent-Length: 8\r\nConnection: close\r\n\r\nnot json")]
    [InlineData("HTTP/1.1 200 OK\r\nX-Tdkd-Protocol: 2\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}")]
    [InlineData("HTTP/1.1 500 Sample\r\nX-Tdkd-Protocol: 1\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")]
    [InlineData("sample")]
    [InlineData("")]
    public async Task Something_else_on_the_socket_is_replaced_and_learns_no_secret(string reply)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Nobody can take a pipe away from its server, which has its own test");
        await using var world = new BrokerWorld();
        Directory.CreateDirectory(Path.GetDirectoryName(world.Address)!);
        using var stranger = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        stranger.Bind(new UnixDomainSocketEndPoint(world.Address));
        stranger.Listen();
        var heard = new MemoryStream();
        var listening = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var connection = await stranger.AcceptAsync();
                    var buffer = new byte[8192];
                    var count = await connection.ReceiveAsync(buffer);
                    lock (heard)
                    {
                        heard.Write(buffer, 0, count);
                    }

                    if (reply.Length > 0)
                    {
                        await connection.SendAsync(Encoding.ASCII.GetBytes(reply));
                    }
                    else
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2));
                    }
                }
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
            }
        }, TestContext.Current.CancellationToken);

        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor("http://127.0.0.1:9")),
            adjust: environment => environment with { HandoverTimeout = TimeSpan.FromMilliseconds(500) });

        Assert.Equal([BrokerWorld.Profile], (await broker.StatusAsync()).Profiles.Select(profile => profile.Name));
        Assert.Contains(broker.Terminal.Shown, line => line.StartsWith("Something that is not tdkd-broker listens"));
        stranger.Dispose();
        await listening;
        byte[] received;
        lock (heard)
        {
            received = heard.ToArray();
        }

        Assert.StartsWith("GET /status HTTP/1.1", Encoding.ASCII.GetString(received));
        Assert.False(world.Passphrase.IsIn(received), "The passphrase was sent over the socket");
        Assert.False(world.Key.IsIn(received), "The key was sent over the socket");
        Assert.DoesNotContain("POST", Encoding.ASCII.GetString(received));
    }

    [Fact]
    public async Task A_wrong_passphrase_unlocks_nothing_and_leaves_the_running_broker_alone()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(() => [world.ProfileFor("http://127.0.0.1:9")]);
        var running = await world.UnlockAsync(vault);

        var exception = await Assert.ThrowsAsync<VaultException>(
            () => world.UnlockAsync(vault, terminal: new ScriptedTerminal(SentinelKey.Create())));

        Assert.Equal(VaultError.WrongUnlockSecret, exception.Error);
        Assert.NotEmpty((await running.StatusAsync()).Profiles);
    }

    [Theory]
    [InlineData(true, "sample-dev")]
    [InlineData(false, null)]
    public async Task Unlock_refuses_options_that_do_not_say_what_to_unlock(bool all, string? named)
    {
        var options = new UnlockOptions(named is null ? [] : [named], all, []);
        await using var world = new BrokerWorld();
        var vault = world.Vault(
            () => [world.ProfileFor("http://127.0.0.1:9"), world.ProfileFor("http://127.0.0.1:9", name: "sample-work")]);

        var exception = await Assert.ThrowsAsync<UnlockRefusedException>(() => world.UnlockAsync(vault, options));

        Assert.Equal(ExitCodes.InvalidUsage, exception.ExitCode);
        Assert.False(world.IsAddressTaken);
    }

    [Fact]
    public async Task Unlock_stops_before_any_key_is_loaded_when_the_vault_is_missing_rolled_back_or_lacks_the_profile()
    {
        await using var world = new BrokerWorld();
        var missing = world.Vault(world.ProfileFor("http://127.0.0.1:9"));
        missing.Exists = false;
        var rolledBack = world.Vault(world.ProfileFor("http://127.0.0.1:9"));
        rolledBack.HighestSeen = 5;
        var empty = world.Vault();
        var other = world.Vault(world.ProfileFor("http://127.0.0.1:9"));

        Assert.Equal(VaultError.NotFound, (await Assert.ThrowsAsync<VaultException>(() => world.UnlockAsync(missing))).Error);
        Assert.Equal(VaultError.RolledBack, (await Assert.ThrowsAsync<VaultException>(() => world.UnlockAsync(rolledBack))).Error);
        Assert.Equal(VaultError.NotFound, (await Assert.ThrowsAsync<VaultException>(() => world.UnlockAsync(empty))).Error);
        Assert.Equal(
            VaultError.NotFound,
            (await Assert.ThrowsAsync<VaultException>(
                () => world.UnlockAsync(other, new UnlockOptions(["sample-work"], false, [])))).Error);
        Assert.Equal(0, missing.TimesOpened);
        Assert.False(world.IsAddressTaken);
    }

    [Fact]
    public async Task Unlock_needs_a_terminal()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(world.ProfileFor("http://127.0.0.1:9"));

        await Assert.ThrowsAsync<NoTerminalException>(() => world.UnlockAsync(
            vault, adjust: environment => environment with { OpenTerminal = () => throw new NoTerminalException() }));

        Assert.Equal(0, vault.TimesOpened);
    }

    [Fact]
    public async Task A_variable_that_no_option_names_stops_unlock_before_the_prompt()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(world.ProfileFor("http://127.0.0.1:9"));
        var terminal = new ScriptedTerminal(world.Passphrase);

        await Assert.ThrowsAsync<UnsafeEnvironmentException>(() => world.UnlockAsync(
            vault,
            terminal: terminal,
            adjust: environment => environment with { VariableNames = () => ["HOME", "SAMPLE_KEY"] }));
        await Assert.ThrowsAsync<UnsafeEnvironmentException>(() => world.UnlockAsync(
            vault,
            new UnlockOptions([], false, ["LD_PRELOAD"]),
            terminal: terminal,
            adjust: environment => environment with { VariableNames = () => ["HOME", "LD_PRELOAD"] }));

        Assert.Empty(terminal.Shown);
    }

    [Theory]
    [InlineData("sk-sample\nX-Injected: 1")]
    [InlineData("sk-sample\r\n")]
    [InlineData("sk sample")]
    [InlineData("sk-sämple")]
    [InlineData("")]
    public async Task A_key_that_could_change_the_header_is_refused_at_unlock(string key)
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(() =>
        {
            var profile = world.ProfileFor("http://127.0.0.1:9");
            profile.Bindings[0].Key = new StoredKey(Encoding.UTF8.GetBytes(key), "sk-sample-…0000");
            return [profile];
        });

        var exception = await Assert.ThrowsAsync<KeySourceException>(() => world.UnlockAsync(vault));

        Assert.DoesNotContain("Injected", exception.Message);
        Assert.False(world.IsAddressTaken);
    }

    [Fact]
    public async Task Without_a_certificate_bundle_unlock_says_what_is_missing()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(world.ProfileFor("https://sample.example"));

        var exception = await Assert.ThrowsAsync<UnlockRefusedException>(() => world.UnlockAsync(
            vault, adjust: environment => environment with { SystemRoots = () => SystemTrustRoots.Load(["/nonexistent/sample.pem"]) }));

        Assert.Equal(ExitCodes.InternalError, exception.ExitCode);
        Assert.Contains("ca-certificates", exception.Message);
        Assert.Contains("/nonexistent/sample.pem", exception.Message);
        Assert.False(world.IsAddressTaken);
    }

    [Fact]
    public async Task A_socket_directory_that_is_a_link_is_not_used()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), SocketsOnly);
        await using var world = new BrokerWorld();
        var directory = Path.GetDirectoryName(world.Address)!;
        var elsewhere = Directory.CreateTempSubdirectory("tdkd-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
            Directory.CreateSymbolicLink(directory, elsewhere);

            var exception = await Assert.ThrowsAsync<UnlockRefusedException>(
                () => world.UnlockAsync(world.Vault(world.ProfileFor("http://127.0.0.1:9"))));

            Assert.Contains("link", exception.Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_socket_path_the_system_cannot_hold_is_refused_with_its_reason()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), SocketsOnly);
        using var directory = new TemporaryDirectory();
        var path = directory.PathOf(new string('s', 120), "broker.sock");

        var exception = Assert.Throws<BrokerChannelException>(() => BrokerSocket.Bind(path));

        Assert.Contains("107 bytes", exception.Message);
    }

    [Fact]
    public async Task An_address_that_no_broker_can_have_stops_unlock_before_the_passphrase()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), SocketsOnly);
        await using var world = new BrokerWorld();
        var user = world.UserWithLongAddress();
        var terminal = new ScriptedTerminal(world.Passphrase);

        var refused = await Assert.ThrowsAsync<UnlockRefusedException>(() => world.UnlockAsync(
            world.Vault(world.ProfileFor("http://127.0.0.1:9")),
            terminal: terminal,
            adjust: environment => environment with { User = user }));

        Assert.Equal(ExitCodes.InternalError, refused.ExitCode);
        Assert.Contains("which the system does not allow", refused.Message);
        Assert.Contains(BrokerAddress.ForUser(user).Location, refused.Message);
        Assert.Empty(terminal.Shown);
    }

    [Fact]
    public async Task The_command_reports_a_refusal_with_its_exit_code()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(world.ProfileFor("http://127.0.0.1:9"));
        var root = new RootCommand { UnlockCommand.Create(() => world.Environment(vault, new ScriptedTerminal(world.Passphrase))) };
        using var error = new StringWriter();

        var exitCode = await root.Parse(["unlock", "--all", "--profile", "sample-dev"])
            .InvokeAsync(new InvocationConfiguration { Error = error }, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.InvalidUsage, exitCode);
        Assert.Equal("tdkd-broker: Use either --profile or --all, not both", error.ToString().Trim());
    }

    [Fact]
    public async Task The_vault_on_disk_opens_with_its_passphrase_and_its_key_goes_to_the_upstream()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        using (var created = LocalVault.Open(TdkdPaths.For(world.User)).Create(world.Passphrase.Bytes, withRecovery: false))
        {
            var payload = new VaultPayload();
            payload.Profiles.Add(world.ProfileFor(upstream.Origin));
            created.Session.Save(payload);
        }

        var wrong = await Assert.ThrowsAsync<VaultException>(() => world.UnlockAsync(
            world.Vault(), adjust: WithVaultOnDisk, terminal: new ScriptedTerminal(SentinelKey.Create())));
        var broker = await world.UnlockAsync(world.Vault(), adjust: WithVaultOnDisk);
        var answer = await broker.ForwardAsync();

        Assert.Equal(VaultError.WrongUnlockSecret, wrong.Error);
        Assert.Equal(200, answer.Status);
        Assert.Equal($"Bearer {world.Key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);

        static UnlockEnvironment WithVaultOnDisk(UnlockEnvironment environment) =>
            environment with { OpenStore = LocalVault.Open };
    }

    [Fact]
    public async Task Without_a_vault_on_disk_unlock_points_to_setup_and_creates_nothing()
    {
        await using var world = new BrokerWorld();

        var exception = await Assert.ThrowsAsync<VaultException>(() => world.UnlockAsync(
            world.Vault(), adjust: environment => environment with { OpenStore = LocalVault.Open }));

        Assert.Equal(VaultError.NotFound, exception.Error);
        Assert.Contains("tdkd-broker setup", exception.Message);
        Assert.False(Directory.Exists(TdkdPaths.For(world.User).DataDirectory));
    }

    [Fact]
    public async Task Lock_stops_the_running_broker_and_is_harmless_without_one()
    {
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor("http://127.0.0.1:9")));

        var locked = await RunLockAsync(world);
        var again = await RunLockAsync(world);

        Assert.Equal((ExitCodes.Success, "Locked: the keys are wiped and the broker has stopped."), (locked.ExitCode, locked.Output));
        Assert.Equal(ExitCodes.Success, await broker.Run);
        Assert.Equal(
            (ExitCodes.Success, $"No broker answers at {world.Address}, so nothing was locked."), (again.ExitCode, again.Output));
    }

    [Fact]
    public async Task Lock_says_so_when_something_else_holds_the_address()
    {
        await using var world = new BrokerWorld();
        using var stranger = world.Occupy(_ => "sample");

        var result = await RunLockAsync(world);

        Assert.Equal(ExitCodes.InternalError, result.ExitCode);
        Assert.Contains("not tdkd-broker", result.Error);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunLockAsync(BrokerWorld world)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await new RootCommand { LockCommand.Create(() => world.User) }.Parse(["lock"])
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString().Trim(), error.ToString().Trim());
    }

    private static string Authority()
    {
        using var authority = new TestCertificateAuthority();
        return authority.CertificatePem;
    }
}
