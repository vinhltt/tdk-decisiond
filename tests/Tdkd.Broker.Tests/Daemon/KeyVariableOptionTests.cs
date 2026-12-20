using Tdkd.Broker.Daemon;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// The command line of a running broker can be read by every program on the computer, so a key that was pasted in place of
/// the name of a variable must not stay there.
/// </summary>
public sealed class KeyVariableOptionTests
{
    public KeyVariableOptionTests() => BrokerWorld.RequireSystem();

    [Fact]
    public async Task A_key_pasted_as_the_name_stops_unlock_before_the_prompt()
    {
        await using var world = new BrokerWorld();
        var pasted = SentinelKey.Create();
        var terminal = new ScriptedTerminal(world.Passphrase);

        var exception = await Assert.ThrowsAsync<UnsafeEnvironmentException>(() => world.UnlockAsync(
            world.Vault(world.ProfileFor("http://127.0.0.1:9")), new UnlockOptions([], false, [pasted.Value]), terminal: terminal));

        Assert.False(pasted.IsIn(exception.Message));
        Assert.Empty(terminal.Shown);
        Assert.False(world.IsAddressTaken);
    }

    /// <summary>
    /// It has the form of a name, so the vault is asked whether it is one. A name that the vault has as well is repeated in
    /// the message, which other tests check.
    /// </summary>
    [Fact]
    public async Task A_name_that_neither_a_variable_nor_the_vault_has_stops_unlock_without_being_repeated()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux takes keys from outside the vault");
        await using var world = new BrokerWorld();

        var exception = await Assert.ThrowsAsync<KeySourceException>(() => world.UnlockAsync(
            world.Vault(world.ProfileFor("http://127.0.0.1:9")), new UnlockOptions([], false, ["SAMPLE0A1B2C3D4E5F"])));

        Assert.Equal(ExitCodes.KeySourceRejected, BrokerFailure.Describe(exception).ExitCode);
        Assert.DoesNotContain("SAMPLE0A1B2C3D4E5F", exception.Message);
        Assert.Contains("is not set", exception.Message);
        Assert.False(world.IsAddressTaken);
    }
}
