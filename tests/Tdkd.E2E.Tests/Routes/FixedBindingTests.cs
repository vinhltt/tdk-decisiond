using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Routes;

/// <summary>Where a key goes is fixed at unlock. Nothing that changes a file afterwards moves it.</summary>
public class FixedBindingTests
{
    [Fact]
    public async Task Editing_the_settings_sends_the_key_nowhere_else()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var other = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();

        await File.WriteAllTextAsync(
            user.ConfigFile,
            $$"""
            {
              "schema_version": 1,
              "default_profile": "{{BrokerSandbox.Profile}}",
              "local_endpoints": [{ "name": "{{BrokerSandbox.Endpoint}}", "origin": "{{other.Origin}}", "format": "systemone" }],
              "endpoints": [{ "name": "{{BrokerSandbox.Endpoint}}", "origin": "{{other.Origin}}" }],
              "origin": "{{other.Origin}}"
            }
            """,
            TestContext.Current.CancellationToken);
        var byDefault = await user.AskAsync();
        var byName = await user.AskAsync("--provider", BrokerSandbox.Endpoint);

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (byDefault.ExitCode, byName.ExitCode));
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);

        // The entry in the settings is an endpoint of its own that the client calls without the broker, and so without a key.
        Assert.DoesNotContain("Authorization", Assert.Single(other.Requests).Headers.Keys);
    }

    [Fact]
    public async Task Changing_the_vault_takes_effect_only_after_the_next_unlock()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var other = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();

        var setup = await user.RunBrokerAsync(["setup"], []);
        Assert.Equal(ExitCodes.InvalidUsage, setup.ExitCode);
        var replaced = SentinelKey.Create();
        var added = await user.RunVaultCommandAsync(
            ["key", "add", "--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint],
            [
                PtyStep.TypeText("Replace it? [y/N] ", "y\n"), .. BrokerSandbox.AgreeToHttp(upstream.Origin),
                PtyStep.TypeFile("(not shown while you type): ", user.FileWith(replaced)),
            ]);
        Assert.Contains("The running broker still uses the old settings.", added.StandardOutput);
        await AssertNextRequestUsesAsync(user, upstream, key);

        await user.RunVaultCommandAsync(
            ["endpoint", "rm", BrokerSandbox.Endpoint, "--profile", BrokerSandbox.Profile], PtyStep.TypeText("[y/N] ", "y\n"));
        var moved = await user.AddEndpointAsync(BrokerSandbox.Profile, BrokerSandbox.Endpoint, other.Origin);
        await AssertNextRequestUsesAsync(user, upstream, key);
        Assert.Empty(other.Requests);

        await user.UnlockAsync();
        var before = upstream.Requests.Count;
        await AssertNextRequestUsesAsync(user, other, moved);
        Assert.Equal(before, upstream.Requests.Count);
    }

    private static async Task AssertNextRequestUsesAsync(BrokerSandbox user, FakeUpstream upstream, SentinelKey key)
    {
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal($"Bearer {key.Value}", upstream.Requests[^1].Headers["Authorization"]);
    }
}
