using System.Runtime.Versioning;
using System.Text;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.Vault.Payload;

namespace Tdkd.E2E.Tests.KeySources;

[UnsupportedOSPlatform("windows")]
public sealed class EnvironmentKeyTests
{
    private const string Variable = "SAMPLE_PROVIDER_KEY";

    [Fact]
    public async Task A_key_from_the_environment_reaches_the_provider_and_nobody_else()
    {
        await using var world = await UnlockWorld.CreateAsync();
        world.CreateVault(new EnvironmentKey(Variable));
        var key = SentinelKey.Create();

        var unlocked = await world.UnlockAsync(Set(key), "--key-env", Variable);

        Assert.Equal((ExitCodes.Success, ""), (unlocked.ExitCode, unlocked.StandardError));
        Assert.Contains("key from an environment variable", unlocked.Screen);
        AssertShowsNoKey(ProcessProbe.ReadEnvironment(await world.FindDaemonAsync()), key);
        Assert.Equal($"Bearer {key.Value}", await world.ForwardAsync("sample-1"));

        var status = await world.StatusAsync();
        Assert.Contains("key source env", status);
        Assert.False(key.IsIn(status + unlocked.Screen + unlocked.StandardOutput + world.ReadWrittenFiles()));
    }

    [Fact]
    public async Task The_environment_holds_no_key_even_where_it_can_be_read()
    {
        await using var world = await UnlockWorld.CreateWithoutProtectionAsync();
        world.CreateVault(new EnvironmentKey(Variable));
        var key = SentinelKey.Create();
        var other = SentinelKey.Create();

        var unlocked = await world.UnlockAsync(Set(key, ("SAMPLE_UNRELATED", other.Value)), "--key-env", Variable);

        Assert.Equal(ExitCodes.Success, unlocked.ExitCode);
        var environment = ProcessProbe.ReadEnvironment(await world.FindDaemonAsync());
        Assert.NotNull(environment);
        Assert.True(other.IsIn(environment), "The probe does not find a value that is there");
        Assert.Contains(Variable, Encoding.ASCII.GetString(environment));
        Assert.False(key.IsIn(environment), "The key is still in the environment");
        Assert.Equal($"Bearer {key.Value}", await world.ForwardAsync("sample-1"));
    }

    [Fact]
    public async Task While_the_passphrase_is_typed_only_one_copy_of_the_key_exists()
    {
        await using var world = await UnlockWorld.CreateWithoutProtectionAsync();
        world.CreateVault(new EnvironmentKey(Variable));
        var key = SentinelKey.Create();

        var unlocking = world.StartUnlockAsync(Set(key), "--key-env", Variable);
        var (launcher, daemon) = await world.FindUnlockingAsync();
        await Task.Delay(500, TestContext.Current.CancellationToken); // the runtime of the daemon has started by then
        var inLauncher = await ProcessProbe.CountInMemoryAsync(launcher, key);
        var inDaemon = await ProcessProbe.CountInMemoryAsync(daemon, key);
        ProcessProbe.Interrupt(ProcessProbe.GroupOf(launcher));
        var ended = await unlocking;

        Assert.Contains(UnlockWorld.Prompt, ended.Screen);
        Assert.Equal((0, 0), inLauncher);
        Assert.Equal((1, 0), inDaemon);
    }

    [Fact]
    public async Task While_the_broker_serves_the_only_copy_of_the_key_is_the_header_it_sends()
    {
        await using var world = await UnlockWorld.CreateWithoutProtectionAsync();
        world.CreateVault(new EnvironmentKey(Variable));
        var key = SentinelKey.Create();
        ProcessProbe.AdoptOrphans();

        Assert.Equal(ExitCodes.Success, (await world.UnlockAsync(Set(key), "--key-env", Variable)).ExitCode);

        // The header is a text of the runtime. Lock overwrites it; a copy anywhere else would outlive the lock.
        Assert.Equal((0, 1), await ProcessProbe.CountInMemoryAsync(await world.FindDaemonAsync(), key));
    }

    [Fact]
    public async Task A_second_unlock_without_the_variable_is_refused_by_its_name_and_leaves_the_first_broker_alone()
    {
        await using var world = await UnlockWorld.CreateAsync();
        world.CreateVault(new EnvironmentKey(Variable));
        var key = SentinelKey.Create();
        Assert.Equal(ExitCodes.Success, (await world.UnlockAsync(Set(key), "--key-env", Variable)).ExitCode);
        var first = await world.FindDaemonAsync();

        var missing = await world.UnlockAsync(new Dictionary<string, string?>(), "--key-env", Variable);
        var unnamed = await world.UnlockAsync(Set(key));

        Assert.Equal((ExitCodes.KeySourceRejected, ExitCodes.KeySourceRejected), (missing.ExitCode, unnamed.ExitCode));
        Assert.Contains($"{Variable}, which is not set", missing.StandardError);
        Assert.Contains($"{Variable}, which no --key-env option names", unnamed.StandardError);
        Assert.False(key.IsIn(unnamed.StandardError + unnamed.Screen));
        Assert.Equal(first, Assert.Single(world.FindBrokers()));
        Assert.Equal($"Bearer {key.Value}", await world.ForwardAsync("sample-1"));
    }

    [Fact]
    public async Task The_passphrase_is_asked_on_the_terminal_when_the_output_goes_into_a_pipe()
    {
        await using var world = await UnlockWorld.CreateAsync();
        world.CreateVault(new EnvironmentKey(Variable));
        var key = SentinelKey.Create();

        // As under a secret manager, which gives the program it runs a pipe, not its own terminal, and reads it to the end.
        var unlocked = await world.UnlockFromShellAsync(
            "{ \"$@\"; echo \"exit $?\" >/dev/tty; } 2>&1 | cat", Set(key), "--key-env", Variable);

        Assert.Equal((ExitCodes.Success, ""), (unlocked.ExitCode, unlocked.StandardOutput));
        Assert.Contains(UnlockWorld.Prompt, unlocked.Screen);
        Assert.Contains("Unlocked 1 profile(s).", unlocked.Screen);
        Assert.Contains("exit 0", unlocked.Screen);
        await world.FindDaemonAsync();
        Assert.Equal($"Bearer {key.Value}", await world.ForwardAsync("sample-1"));
    }

    [Theory]
    [InlineData("HOME")]
    [InlineData("LD_PRELOAD")]
    [InlineData("DYLD_INSERT_LIBRARIES")]
    public async Task No_key_comes_from_a_variable_with_another_purpose(string variable)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows, keys come only from the vault, which has its own test");

        var result = await ProcessRunner.RunAsync(PublishedBinaries.Broker, ["unlock", "--key-env", variable]);

        Assert.Equal(ExitCodes.UnsafeEnvironment, result.ExitCode);
        Assert.Contains("--key-env names a variable no key may come from", result.StandardError);
    }

    /// <summary>A running broker would show it to every program on the computer, in its command line.</summary>
    [Fact]
    public async Task A_key_in_place_of_the_name_is_refused_before_the_passphrase_and_not_repeated()
    {
        await using var world = await UnlockWorld.CreateAsync();
        world.CreateVault(new EnvironmentKey(Variable));
        var key = SentinelKey.Create();

        var pasted = await world.UnlockAsync(Set(key), "--key-env", key.Value);
        var assigned = await world.UnlockAsync(Set(key), "--key-env", $"{Variable}={key.Value}");

        foreach (var refused in new[] { pasted, assigned })
        {
            Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
            Assert.Contains("history of your shell", refused.StandardError);
            Assert.DoesNotContain(UnlockWorld.Prompt, refused.Screen);
            Assert.False(key.IsIn(refused.Screen + refused.StandardOutput + refused.StandardError));
        }

        Assert.Empty(world.FindBrokers());
    }

    /// <summary>Linux refuses to show the environment. macOS shows it to every program of the user, so it has to be clean.</summary>
    private static void AssertShowsNoKey(byte[]? environment, SentinelKey key)
    {
        Assert.Equal(OperatingSystem.IsLinux(), environment is null);
        Assert.False(key.IsIn(environment ?? []), "The key is still in the environment");
    }

    private static Dictionary<string, string?> Set(SentinelKey key, params (string Name, string Value)[] more) =>
        more.Append((Name: Variable, key.Value)).ToDictionary(variable => variable.Name, variable => (string?)variable.Value);
}
