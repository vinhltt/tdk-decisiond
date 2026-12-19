using System.Runtime.Versioning;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Contracts;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.KeySources;

/// <summary>A vault that comes from Linux can hold a key whose source Windows does not have.</summary>
[SupportedOSPlatform("windows")]
public sealed class KeysOfAnotherSystemTests
{
    public KeysOfAnotherSystemTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    public static TheoryData<bool> FromHelper => [false, true];

    [Theory]
    [MemberData(nameof(FromHelper))]
    public async Task Unlock_says_how_to_replace_the_key_and_starts_no_broker(bool fromHelper)
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(() =>
        {
            var profile = world.ProfileFor("http://127.0.0.1:9");
            profile.Bindings[0].Key = fromHelper
                ? new HelperKey { FileName = "/usr/bin/sample", Sha256 = new string('0', 64), Arguments = [], PassedVariables = [] }
                : new EnvironmentKey("SAMPLE_KEY");
            return [profile];
        });

        var exception = await Assert.ThrowsAsync<KeySourceException>(() => world.UnlockAsync(vault));

        Assert.Equal(ExitCodes.KeySourceRejected, BrokerFailure.Describe(exception).ExitCode);
        Assert.Contains("Replace it with 'tdkd-broker key add'", exception.Message);
        Assert.DoesNotContain("--key-env", exception.Message);
        Assert.False(world.IsAddressTaken);
    }
}
