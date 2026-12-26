using System.Globalization;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Batch;

/// <summary>A batch of questions, from the settings that the user makes to the line of each answer.</summary>
public class BatchTests
{
    /// <summary>
    /// The upstream answers the first questions, then limits the rate and names the end of that limit only in the header that
    /// OpenRouter uses, and rejects one question.
    /// </summary>
    [Fact]
    public async Task A_batch_waits_out_a_rate_limit_and_reports_each_question_on_its_own()
    {
        const int Count = 12;
        await using var upstream = await FakeUpstream.StartAsync();
        var running = 0;
        var mostRunning = 0;
        var received = 0;
        var gate = new Lock();
        upstream.Respond = request =>
        {
            int number;
            lock (gate)
            {
                mostRunning = Math.Max(mostRunning, ++running);
                number = ++received;
            }

            Thread.Sleep(50);
            lock (gate)
            {
                running--;
            }

            return number is 5 or 6 ? Limited()
                : QuestionIn(request) == "q3" ? new FakeResponse(400, """{"error":{"message":"sample reason"}}""")
                : SystemOne.Noul();
        };
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await SetLimitsAsync(user, "--max-parallel", "8");
        await SetLimitsAsync(user, "--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint, "--max-parallel", "3");
        await user.UnlockAsync();

        var status = await user.RunClientAsync("status");
        var batch = await user.RunClientInAsync(
            null,
            ["decide-batch"],
            input: string.Join('\n', Enumerable.Range(1, Count).Select(number =>
                JsonSerializer.Serialize(new { id = $"q{number}", kind = "noul", question = $"q{number}", state = "sample" }))));

        Assert.Contains("batch limits: 3 at a time (profile), no limit per minute (default)", status.StandardOutput);
        Assert.True(batch.ExitCode == ExitCodes.BatchIncomplete, batch.StandardError);
        var lines = batch.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => JsonDocument.Parse(line).RootElement)
            .ToDictionary(line => line.GetProperty("id").GetString()!);
        Assert.Equal(Enumerable.Range(1, Count).Select(number => $"q{number}").Order(), lines.Keys.Order());
        var error = lines["q3"].GetProperty("error");
        Assert.Equal((42, "request_rejected"), (error.GetProperty("exit_code").GetInt32(), error.GetProperty("reason").GetString()));
        Assert.All(
            lines.Where(line => line.Key != "q3"),
            line => Assert.True(line.Value.GetProperty("answer").GetProperty("answer").GetBoolean(), line.Key));
        Assert.EndsWith(
            $"tdkd: {Count - 1} of {Count} questions were answered. Without an answer: 1 request_rejected",
            batch.StandardError.TrimEnd());

        // Only the questions that met the limit were sent twice.
        var asked = upstream.Requests.Select(QuestionIn).CountBy(question => question).ToDictionary();
        Assert.Equal(Count, asked.Count);
        Assert.Equal(Count + 2, asked.Values.Sum());
        Assert.InRange(mostRunning, 2, 3);
        user.AssertNothingLeaked(key);
    }

    [Fact]
    public async Task The_broker_serves_as_many_questions_at_a_time_as_the_settings_can_allow()
    {
        await using var upstream = await SystemOne.StartAsync();
        upstream.Respond = _ => SystemOne.Noul() with { Delay = TimeSpan.FromMilliseconds(200) };
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await SetLimitsAsync(user, "--max-parallel", "64");
        await user.UnlockAsync();

        var batch = await user.RunClientInAsync(
            null,
            ["decide-batch"],
            input: string.Join('\n', Enumerable.Range(1, 500).Select(number =>
                JsonSerializer.Serialize(new { id = $"q{number}", kind = "noul", question = "Sample?", state = "sample" }))));

        Assert.True(batch.ExitCode == ExitCodes.Success, batch.StandardError);
        Assert.Equal("tdkd: 500 of 500 questions were answered", batch.StandardError.TrimEnd());
        Assert.Equal(500, upstream.Requests.Count);
    }

    [Fact]
    public async Task A_budget_that_is_used_up_in_the_middle_ends_the_batch()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync(
            ["budget", "set", "--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint, "--requests-per-day", "2"]);
        await SetLimitsAsync(user, "--max-parallel", "1");
        await user.UnlockAsync();
        var file = user.FileWith(string.Join('\n', Enumerable.Range(1, 5).Select(number =>
            JsonSerializer.Serialize(new { id = $"q{number}", kind = "noul", question = "Sample?", state = "sample" }))));

        var batch = await user.RunClientAsync("decide-batch", "--request-file", file);

        Assert.True(batch.ExitCode == ExitCodes.BatchIncomplete, batch.StandardError);
        Assert.Equal(2, upstream.Requests.Count);
        Assert.Contains("tdkd-broker budget set", batch.StandardError);
        Assert.EndsWith(
            "tdkd: 2 of 5 questions were answered. Without an answer: 2 not_sent, 1 budget", batch.StandardError.TrimEnd());
    }

    private static FakeResponse Limited() => new(429, "{}")
    {
        Headers = new Dictionary<string, string>
        {
            ["X-RateLimit-Reset"] =
                DateTimeOffset.UtcNow.AddSeconds(2).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        },
    };

    private static async Task SetLimitsAsync(BrokerSandbox user, params string[] options) => BrokerSandbox.AssertSuccess(
        await user.RunBrokerAsync(["rate-limit", "set", .. options], []), "rate-limit set");

    private static string QuestionIn(RecordedRequest request) => JsonDocument.Parse(request.BodyText).RootElement
        .GetProperty("questions").GetProperty("answer").GetProperty("instructions").GetString()!;
}
