using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Live;

/// <summary>A real provider turns down the first model of a list, and the second one answers. See <see cref="LiveKey"/>.</summary>
public class LiveModelOrderTests
{
    /// <summary>One for each model, and more because the client repeats a request when the provider is busy.</summary>
    private const int RequestsPerDay = 5;

    private const string MissingModel = "sample/no-such-model";

    [Fact]
    public async Task The_next_model_answers_when_the_provider_does_not_know_the_first_one()
    {
        const string provider = ProviderNames.OpenRouter;
        var key = LiveKey.Require(provider);
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(BrokerSandbox.Profile);
        await user.RunVaultCommandAsync(["key", "add", "--profile", BrokerSandbox.Profile, "--provider", provider], key.Steps);
        await user.RunVaultCommandAsync(
            ["budget", "set", "--profile", BrokerSandbox.Profile, "--provider", provider, "--requests-per-day", $"{RequestsPerDay}"]);
        BrokerSandbox.AssertSuccess(
            await user.RunBrokerAsync(
                ["profile", "set-models", BrokerSandbox.Profile, $"{provider}/{MissingModel}", provider], []),
            "profile set-models");
        await user.UnlockAsync();

        var answer = await user.AskAsync();

        await user.LockAsync();
        key.AssertNotLeakedBy(user);
        var output = TestContext.Current.TestOutputHelper!;
        output.WriteLine($"exit code {answer.ExitCode}: {answer.StandardOutput}{PublicLog.ErrorOf(answer)}");
        output.WriteLine(SharedFile.ReadAllText(user.AuditLog));

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        var skipped = Assert.Single(JsonDocument.Parse(answer.StandardOutput).RootElement.GetProperty("fallback_from").EnumerateArray());
        Assert.Equal((provider, MissingModel), (skipped.GetProperty("provider").GetString(), skipped.GetProperty("model").GetString()));
        Assert.Equal("request_rejected", skipped.GetProperty("reason").GetString());
        Assert.Contains($"\"model\":\"{MissingModel}\"", SharedFile.ReadAllText(user.AuditLog));
    }
}
