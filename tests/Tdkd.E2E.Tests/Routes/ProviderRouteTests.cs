using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Routes;

/// <summary>
/// The client builds method and path of every provider, and the broker compares them with its own table. Both are released
/// together, so they must agree.
/// </summary>
/// <remarks>
/// No test calls a real provider. Each binding here has a budget of zero: the broker looks up the route first and the budget
/// second, so a known route ends with "budget used up" before anything is sent, and an unknown one with "not allowed".
/// </remarks>
public class ProviderRouteTests
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        [ProviderNames.TypeSafe] = "/v1/systemone",
        [ProviderNames.OpenRouter] = "/api/v1/decisions",
        [ProviderNames.OpenAi] = "/v1/decisions",
        [ProviderNames.Gemini] = "/v1beta/decisions",
        [ProviderNames.VercelAiGateway] = "/v1/decisions",
        [ProviderNames.Cloudflare] = "/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2",
    };

    [Fact]
    public async Task The_broker_knows_the_route_that_the_client_builds_for_every_provider()
    {
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(BrokerSandbox.Profile);
        foreach (var provider in ProviderNames.All)
        {
            string[] account = provider == ProviderNames.Cloudflare ? ["--account-id", "sample-account"] : [];
            await user.RunVaultCommandAsync(
                ["key", "add", "--profile", BrokerSandbox.Profile, "--provider", provider, .. account],
                PtyStep.TypeFile("(not shown while you type): ", user.FileWith(SentinelKey.Create())));
            await user.RunVaultCommandAsync(
                ["budget", "set", "--profile", BrokerSandbox.Profile, "--provider", provider, "--requests-per-day", "0"]);
        }

        await user.UnlockAsync();
        using var connection = user.Connect();
        foreach (var provider in ProviderNames.All)
        {
            var answer = await user.AskAsync("--provider", provider);
            Assert.Equal((provider, ExitCodes.BudgetExhausted), (provider, answer.ExitCode));

            var entry = JsonDocument.Parse(File.ReadLines(user.AuditLog).Last()).RootElement;
            Assert.Equal(
                (provider, "POST", Paths[provider], BrokerErrorCodes.BudgetExhausted),
                (TextOf(entry, "binding"), TextOf(entry, "method"), TextOf(entry, "path"), TextOf(entry, "error")));

            // With the same empty budget, any other path is refused as a path.
            var (_, error, _) = await connection.ForwardAsync(Paths[provider] + "/sample", binding: provider);
            Assert.Equal((provider, BrokerErrorCodes.RouteNotAllowed), (provider, error));
        }

        // The account is filled in by the broker; a caller that names one itself asks for a route that does not exist.
        var resolved = Paths[ProviderNames.Cloudflare].Replace("{account_id}", "sample-account", StringComparison.Ordinal);
        Assert.Equal(
            BrokerErrorCodes.RouteNotAllowed,
            (await connection.ForwardAsync(resolved, binding: ProviderNames.Cloudflare)).Error);
        Assert.DoesNotContain("sample-account", await File.ReadAllTextAsync(user.AuditLog, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("sample-account", JsonSerializer.Serialize(await connection.GetStatusAsync()));
    }

    private static string? TextOf(JsonElement entry, string name) => entry.GetProperty(name).GetString();
}
