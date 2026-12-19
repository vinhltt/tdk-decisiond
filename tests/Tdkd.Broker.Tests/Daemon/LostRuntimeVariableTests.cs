using System.CommandLine;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// One command runs with <c>XDG_RUNTIME_DIR</c>, as in a terminal, and the other without it, as under a program that cleans
/// the environment. The folder of the login session exists in both cases, so both have to mean the same broker.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LostRuntimeVariableTests
{
    /// <summary>A broker that nobody told to stop would serve for hours, and the test would wait with it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static readonly UnlockOptions NoOptions = new([], false, []);

    public LostRuntimeVariableTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux has a folder for each login session");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Lock_reaches_the_broker(bool unlockHasVariable, bool lockHasVariable)
    {
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor("http://127.0.0.1:9")), NoOptions,
            environment => environment with { User = UserOf(world, unlockHasVariable) });
        using var output = new StringWriter();

        var exitCode = await new RootCommand { LockCommand.Create(() => UserOf(world, lockHasVariable)) }.Parse(["lock"])
            .InvokeAsync(new InvocationConfiguration { Output = output }, Token);

        Assert.StartsWith("Locked: the keys are wiped", output.ToString());
        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (exitCode, await broker.Run.WaitAsync(Patience, Token)));
    }

    [Fact]
    public async Task A_second_unlock_replaces_the_broker_instead_of_leaving_two()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(() => [world.ProfileFor("http://127.0.0.1:9")]);
        var first = await world.UnlockAsync(vault);

        var second = await world.UnlockAsync(vault, NoOptions, environment => environment with { User = UserOf(world, hasVariable: false) });

        Assert.Equal(ExitCodes.Success, await first.Run.WaitAsync(Patience, Token));
        Assert.Equal("sample-dev", Assert.Single((await second.StatusAsync()).Profiles).Name);
    }

    private static UserEnvironment UserOf(BrokerWorld world, bool hasVariable) => hasVariable
        ? world.User
        : world.User with { Variable = _ => null, SessionDirectory = world.User.Variable("XDG_RUNTIME_DIR") };
}
