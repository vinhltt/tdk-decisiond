using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.KeySources;

[UnsupportedOSPlatform("windows")]
public sealed class UnlockTests
{
    public UnlockTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows, keys come only from the vault");

    [Fact]
    public async Task A_profile_the_user_agreed_to_keep_is_never_left_out_because_its_variable_is_missing()
    {
        await using var world = new BrokerWorld();
        var variableIsSet = true;
        var vault = world.Vault(() =>
        {
            var kept = world.ProfileFor("http://127.0.0.1:9");
            if (!variableIsSet)
            {
                kept.Bindings[0].Key = new EnvironmentKey("SAMPLE_UNLOCK_MISSING");
            }

            return [kept, world.ProfileFor("http://127.0.0.1:9", name: "sample-work")];
        });
        var first = await world.UnlockAsync(vault, new UnlockOptions([BrokerWorld.Profile], false, []));
        variableIsSet = false;

        var exception = await Assert.ThrowsAsync<KeySourceException>(() => world.UnlockAsync(
            vault,
            new UnlockOptions(["sample-work"], false, ["SAMPLE_UNLOCK_MISSING"]),
            terminal: new ScriptedTerminal(world.Passphrase) { Answer = "y" }));

        Assert.Equal(ExitCodes.KeySourceRejected, BrokerFailure.Describe(exception).ExitCode);
        Assert.Contains("SAMPLE_UNLOCK_MISSING, which is not set", exception.Message);
        Assert.Equal([BrokerWorld.Profile], (await first.StatusAsync()).Profiles.Select(profile => profile.Name));
    }
}
