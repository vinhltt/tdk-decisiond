using System.Diagnostics;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Budget;

public class BudgetTests
{
    private static readonly string[] SetBudget =
        ["budget", "set", "--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint];

    [Fact]
    public async Task A_used_up_request_budget_stops_the_client_with_its_own_exit_code()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync([.. SetBudget, "--requests-per-day", "2"]);
        await user.UnlockAsync();

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        var refused = await user.AskAsync();

        Assert.Equal(ExitCodes.BudgetExhausted, refused.ExitCode);
        Assert.Contains("budget_exhausted", refused.StandardError);
        Assert.Equal(2, upstream.Requests.Count);

        // The caller can edit the settings, but the limit is in the vault.
        await File.WriteAllTextAsync(
            user.ConfigFile,
            $$"""
            {
              "schema_version": 1, "default_profile": "{{BrokerSandbox.Profile}}", "requests_per_day": 1000,
              "budget": { "requests_per_day": 1000 }, "budgets": { "{{BrokerSandbox.Endpoint}}": { "requests_per_day": 1000 } }
            }
            """,
            TestContext.Current.CancellationToken);
        Assert.Equal(ExitCodes.BudgetExhausted, (await user.AskAsync()).ExitCode);
        using var connection = user.Connect();
        Assert.Equal(BrokerErrorCodes.BudgetExhausted, (await connection.ForwardAsync()).Error);
        Assert.Equal(2, upstream.Requests.Count);

        // A higher limit counts from the next unlock on, and what was used stays used.
        await user.RunVaultCommandAsync([.. SetBudget, "--requests-per-day", "3"]);
        Assert.Equal(ExitCodes.BudgetExhausted, (await user.AskAsync()).ExitCode);
        await user.UnlockAsync();
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal(ExitCodes.BudgetExhausted, (await user.AskAsync()).ExitCode);
        Assert.Equal(3, upstream.Requests.Count);
    }

    [Fact]
    public async Task A_used_up_token_budget_stops_the_client_too()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync([.. SetBudget, "--input-tokens-per-day", $"{SystemOne.InputTokens + 1}"]);
        await user.UnlockAsync();

        // How many tokens a request costs is known only afterwards, so the one that crosses the limit still goes out.
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal(ExitCodes.BudgetExhausted, (await user.AskAsync()).ExitCode);

        Assert.Equal(2, upstream.Requests.Count);
        Assert.Contains(
            $"used today: 2 requests, {2 * SystemOne.InputTokens} of {SystemOne.InputTokens + 1} input tokens",
            (await user.RunClientAsync("status")).StandardOutput);
    }

    [Fact]
    public async Task Requests_that_arrive_together_do_not_slip_past_the_limit()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync([.. SetBudget, "--requests-per-day", "5"]);
        await user.UnlockAsync();
        using var connection = user.Connect();

        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => connection.ForwardAsync()));

        Assert.Equal(5, answers.Count(answer => answer.Status == 200));
        Assert.Equal(35, answers.Count(answer => answer.Error == BrokerErrorCodes.BudgetExhausted));
        Assert.Equal(5, upstream.Requests.Count);
    }

    [Fact]
    public async Task Requests_that_arrive_together_do_not_slip_past_the_token_limit()
    {
        const string Body = """{"model":"sample-model-1"}""";
        await using var upstream = await SystemOne.StartAsync();

        // As many tokens as were booked, so that it does not matter how late a request arrives.
        upstream.Respond = _ => new FakeResponse(200, $$$"""{"usage":{"input_tokens":{{{Body.Length}}}}}""")
        {
            Delay = TimeSpan.FromMilliseconds(500),
        };
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync([.. SetBudget, "--input-tokens-per-day", $"{2 * Body.Length}"]);
        await user.UnlockAsync();
        using var connection = user.Connect();

        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => connection.ForwardAsync(body: Body)));

        Assert.Equal(2, answers.Count(answer => answer.Status == 200));
        Assert.Equal(38, answers.Count(answer => answer.Error == BrokerErrorCodes.BudgetExhausted));
        Assert.Equal(2, upstream.Requests.Count);
        Assert.Contains(
            $"used today: 2 requests, {2 * Body.Length} of {2 * Body.Length} input tokens",
            (await user.RunClientAsync("status")).StandardOutput);
    }

    [Fact]
    public async Task A_client_that_leaves_early_still_pays_for_its_request()
    {
        await using var upstream = await SystemOne.StartAsync();
        upstream.Respond = _ => SystemOne.Noul() with { Delay = TimeSpan.FromSeconds(1) };
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync([.. SetBudget, "--input-tokens-per-day", "1000"]);
        await user.UnlockAsync();

        Task<(int Status, string? Error, string Body)> left;
        using (var connection = user.Connect())
        {
            left = connection.ForwardAsync();
            await WaitUntilAsync(() => Task.FromResult(upstream.Requests.Count == 1));
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        await WaitUntilAsync(async () => (await user.RunClientAsync("status")).StandardOutput.Contains(
            $"used today: 1 requests, {SystemOne.InputTokens} of 1000 input tokens", StringComparison.Ordinal));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> isTrue)
    {
        for (var patience = Stopwatch.StartNew(); !await isTrue();)
        {
            Assert.True(patience.Elapsed < TimeSpan.FromSeconds(15), "It did not happen in 15 seconds");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
