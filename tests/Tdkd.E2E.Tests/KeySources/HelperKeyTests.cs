using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;

namespace Tdkd.E2E.Tests.KeySources;

[SupportedOSPlatform("linux")]
[Trait("OnlyOn", "Linux")]
public sealed class HelperKeyTests
{
    public HelperKeyTests() => Requirements.Linux(
        "Only Linux takes keys from helpers. That the other systems refuse is tested with the command that adds keys");

    private const string Shell = "/bin/sh";
    private const string KeyVariable = "SAMPLE_PROVIDER_KEY";
    private const string TokenVariable = "SAMPLE_MANAGER_TOKEN";

    [Fact]
    public async Task A_key_from_a_helper_reaches_the_provider_and_the_helper_learns_no_other_key()
    {
        await using var world = await UnlockWorld.CreateAsync();
        var (environmentKey, helperKey, token) = (SentinelKey.Create(), SentinelKey.Create(), SentinelKey.Create());
        var environmentFile = world.Directory.PathOf("helper-environment");
        var descriptorsFile = world.Directory.PathOf("helper-descriptors");
        world.CreateVault(
            new EnvironmentKey(KeyVariable),
            Helper(
                $"read -r all </proc/$$/environ; echo \"$all\" >'{environmentFile}'; "
                + "open=; for entry in /proc/$$/fd/*; do [ -e \"$entry\" ] && open=\"$open${entry##*/} \"; done; "
                + $"echo \"$open\" >'{descriptorsFile}'; "
                + "echo unused >&2; read -r key <\"$0\"; echo \"$key\"",
                [helperKey.WriteTo(world.Directory)],
                [TokenVariable, "HOME"]));

        // Descriptor 9 stands for whatever a careless parent leaves open.
        var unlocked = await world.UnlockFromShellAsync(
            "exec 9</dev/null; exec \"$@\"",
            new Dictionary<string, string?> { [KeyVariable] = environmentKey.Value, [TokenVariable] = token.Value },
            "--key-env", KeyVariable, "--key-env", TokenVariable);

        Assert.Equal((ExitCodes.Success, ""), (unlocked.ExitCode, unlocked.StandardError));
        await world.FindDaemonAsync();
        Assert.Equal($"Bearer {environmentKey.Value}", await world.ForwardAsync("sample-1"));
        Assert.Equal($"Bearer {helperKey.Value}", await world.ForwardAsync("sample-2"));

        var seen = File.ReadAllText(environmentFile);
        Assert.True(token.IsIn(seen), "The helper did not get the variable it needs");
        Assert.False(environmentKey.IsIn(seen), "The helper got a key that was already loaded");
        Assert.DoesNotContain("PATH=", seen);
        Assert.DoesNotContain("XDG_", seen);
        Assert.Equal("0 1 2 \n", File.ReadAllText(descriptorsFile));

        var status = await world.StatusAsync();
        Assert.Contains("key source env", status);
        Assert.Contains("key source exec", status);
        var shown = status + unlocked.Screen + unlocked.StandardOutput + world.ReadWrittenFiles();
        Assert.All([environmentKey, helperKey, token], secret => Assert.False(secret.IsIn(shown)));
    }

    [Fact]
    public async Task While_the_broker_serves_nothing_is_left_of_a_helper_but_the_header_it_sends()
    {
        await using var world = await UnlockWorld.CreateWithoutProtectionAsync();
        var (key, token) = (SentinelKey.Create(), SentinelKey.Create());
        world.CreateVault(Helper("read -r key <\"$0\"; echo \"$key\"", [key.WriteTo(world.Directory)], [TokenVariable]));
        using var memory = await MemoryCounter.CreateAsync();
        ProcessProbe.AdoptOrphans();

        var unlocked = await world.UnlockAsync(
            new Dictionary<string, string?> { [TokenVariable] = token.Value }, "--key-env", TokenVariable);

        Assert.Equal(ExitCodes.Success, unlocked.ExitCode);
        var daemon = await world.FindDaemonAsync();
        Assert.Equal((0, 1), await memory.CountAsync(daemon, key));
        Assert.Equal((0, 0), await memory.CountAsync(daemon, token));
    }

    [Fact]
    public async Task A_helper_that_was_changed_or_fails_stops_unlock_and_is_not_quoted()
    {
        await using var world = await UnlockWorld.CreateAsync();
        var key = SentinelKey.Create();
        var program = world.Directory.PathOf("sh");
        File.Copy(Shell, program);
        var helper = Helper("read -r key <\"$0\"; echo \"$key\"; echo \"$key\" >&2; exit 3", [key.WriteTo(world.Directory)], [], program);
        world.CreateVault(helper);

        var failed = await world.UnlockAsync(new Dictionary<string, string?>());
        File.AppendAllText(program, "x");
        var changed = await world.UnlockAsync(new Dictionary<string, string?>());

        Assert.Equal((ExitCodes.KeySourceRejected, ExitCodes.KeySourceRejected), (failed.ExitCode, changed.ExitCode));
        Assert.Contains("The helper program of sample-1 failed with exit code 3", failed.StandardError);
        Assert.Contains("its content is different", changed.StandardError);
        var shown = failed.Screen + failed.StandardOutput + failed.StandardError + changed.Screen + changed.StandardError;
        Assert.False(key.IsIn(shown + world.ReadWrittenFiles()));
        Assert.Empty(world.FindBrokers());
        Assert.False(File.Exists(world.SocketPath));
    }

    [Fact]
    public async Task Ctrl_C_while_a_helper_hangs_ends_the_helper_as_well()
    {
        await using var world = await UnlockWorld.CreateAsync();
        var pidFile = world.Directory.PathOf("helper-pid");
        world.CreateVault(Helper($"echo $$ >'{pidFile}.new'; /bin/mv '{pidFile}.new' '{pidFile}'; exec /bin/sleep 300", [], []));

        var unlocking = world.UnlockAsync(new Dictionary<string, string?>());
        for (var attempt = 0; attempt < 500 && !File.Exists(pidFile); attempt++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var helper = int.Parse(File.ReadAllText(pidFile), CultureInfo.InvariantCulture);
        var (launcher, daemon) = await world.FindUnlockingAsync();
        ProcessProbe.Interrupt(ProcessProbe.GroupOf(launcher));

        Assert.NotEqual(ExitCodes.Success, (await unlocking).ExitCode);
        Assert.True(await ProcessProbe.HasEndedAsync(helper), "The helper still runs");
        Assert.True(await ProcessProbe.HasEndedAsync(daemon), "The broker still runs");
        Assert.False(File.Exists(world.SocketPath));
    }

    private static HelperKey Helper(string script, string[] arguments, string[] passedVariables, string program = Shell) => new()
    {
        FileName = program,
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(program))),
        Arguments = ["-c", script, .. arguments],
        PassedVariables = passedVariables,
    };
}
