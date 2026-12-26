using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Live;

/// <summary>
/// Asks one binding every kind of question, with the commands an agent uses, and checks that each answer has the type its
/// question asks for. Whether the model judged well is not checked, because that is not up to this program.
/// </summary>
internal static class SampleQuestions
{
    /// <summary>
    /// A real request costs money, so the broker itself stops the test after this many: one for each question, and one more
    /// because the client repeats a request when the provider is busy.
    /// </summary>
    private const int RequestsPerDay = 7;

    private const string ResultsVariable = "TDKD_LIVE_RESULTS";

    private static readonly string[] Colors = ["blue", "seven", "Tuesday"];
    private static readonly string[] Moods = ["angry", "neutral", "happy"];
    private static readonly string[] Teams = ["billing", "technical"];
    private static readonly string[] Sides = ["heads", "tails"];

    private static readonly Question[] All =
    [
        new("is", "noul", ["--question", "Is two plus two equal to four?"], "", IsYesOrNo),
        new("choose", "choice", ["--question", "Which of these is a color?", .. OptionsFrom(Colors)], "", answer => IsOneOf(Colors, answer)),
        new("score", "score",
            ["--question", "How does the author of 'I love this sample, thank you!' feel?", .. OptionsFrom(Moods)], "",
            answer => IsLevelOf(Moods, answer)),

        // Nothing settles these two, so a provider spreads its probabilities. The client must not take the way it rounds them for
        // an answer that contradicts itself.
        new("choose", "choice",
            ["--question", "Which side will a fair coin show after the next toss?", .. OptionsFrom(Sides)], "",
            answer => IsOneOf(Sides, answer)),
        new("score", "score",
            ["--question", "How does the author of 'The box is dented, but the sample works.' feel?", .. OptionsFrom(Moods)], "",
            answer => IsLevelOf(Moods, answer)),

        // Content that is an object and options with a description can be sent only with this command.
        new("decide", "choice", [],
            """
            {
              "kind": "choice",
              "question": "Which team should answer this message?",
              "state": { "subject": "Sample invoice", "text": "Please send me last month's invoice again." },
              "options": [
                { "name": "billing", "description": "Invoices and payments" },
                { "name": "technical", "description": "Errors and outages" }
              ]
            }
            """,
            answer => IsOneOf(Teams, answer)),
    ];

    /// <param name="Kind">Expected in the answer.</param>
    /// <param name="Input">Request JSON for standard input.</param>
    /// <param name="IsTyped">Tells whether <c>answer</c> holds what this kind of question asks for.</param>
    private sealed record Question(string Command, string Kind, string[] Arguments, string Input, Func<JsonElement, bool> IsTyped);

    private sealed record Reply(Question Question, ProcessResult Result, TimeSpan Time)
    {
        /// <summary>One row of a Markdown table.</summary>
        public string Describe(string binding)
        {
            var text = Result.ExitCode == ExitCodes.Success
                ? Result.StandardOutput
                : $"exit code {Result.ExitCode}: {PublicLog.ErrorOf(Result)}";
            var milliseconds = Time.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture);
            return $"| {binding} | {Question.Command} | {milliseconds} ms | `{text.ReplaceLineEndings(" ").Trim()}` |";
        }
    }

    /// <param name="user">Has a vault with one profile, which holds only the binding. The broker is still locked.</param>
    /// <param name="assertNothingLeaked">Runs before anything the programs printed goes into the log of the test.</param>
    public static async Task AskAsync(BrokerSandbox user, string binding, Action assertNothingLeaked)
    {
        await user.RunVaultCommandAsync(
        [
            "budget", "set", "--profile", BrokerSandbox.Profile, "--provider", binding, "--requests-per-day", $"{RequestsPerDay}",
        ]);
        await user.UnlockAsync();

        var models = await user.RunClientAsync("models");
        var replies = new List<Reply>();
        foreach (var question in All)
        {
            var clock = Stopwatch.StartNew();
            var result = await user.RunClientInAsync(null, [question.Command, .. question.Arguments], input: question.Input);
            replies.Add(new Reply(question, result, clock.Elapsed));
        }

        long used;
        using (var connection = user.Connect())
        {
            used = (await connection.GetStatusAsync()).Profiles[0].Bindings[0].Budget.RequestsUsed;
        }

        await user.LockAsync();
        assertNothingLeaked();

        // A failed call cannot be repeated for free, so the log says everything about it that the programs say.
        var rows = string.Join('\n', replies.Select(reply => reply.Describe(binding)));
        var output = TestContext.Current.TestOutputHelper!;
        output.WriteLine(rows);
        output.WriteLine($"{used} of {RequestsPerDay} allowed requests were sent. The audit log of the broker:");
        output.WriteLine(SharedFile.ReadAllText(user.AuditLog));

        AssertListed(models, binding);
        Assert.Multiple([.. replies.Select<Reply, Action>(reply => () => AssertTyped(reply, binding))]);
        Assert.InRange(used, All.Length, RequestsPerDay);
        Assert.Equal(All.Length, CountUpstreamSuccesses(user));
        await SaveAsync(binding, rows);
    }

    private static void AssertListed(ProcessResult models, string binding)
    {
        Assert.True(models.ExitCode == ExitCodes.Success, $"models ended with {models.ExitCode}: {models.StandardError}");
        var list = JsonDocument.Parse(models.StandardOutput).RootElement;
        Assert.Equal(BrokerSandbox.Profile, TextOf(list, "profile"));
        var only = Assert.Single(list.GetProperty("providers").EnumerateArray());
        Assert.Equal(binding, TextOf(only, "provider"));
        Assert.False(string.IsNullOrWhiteSpace(TextOf(only, "default_model")));
    }

    private static void AssertTyped(Reply reply, string binding)
    {
        Assert.True(reply.Result.ExitCode == ExitCodes.Success, reply.Describe(binding));
        var answer = JsonDocument.Parse(reply.Result.StandardOutput).RootElement;
        Assert.Equal(1, answer.GetProperty("schema_version").GetInt32());
        Assert.Equal(reply.Question.Kind, TextOf(answer, "kind"));
        Assert.True(reply.Question.IsTyped(answer.GetProperty("answer")), reply.Describe(binding));
        Assert.False(string.IsNullOrWhiteSpace(TextOf(answer, "model")));
        Assert.Equal((binding, BrokerSandbox.Profile), (TextOf(answer, "provider"), TextOf(answer, "profile")));
        if (answer.TryGetProperty("p", out var probability))
        {
            Assert.InRange(probability.GetDouble(), 0, 1);
        }
    }

    /// <summary>The broker writes the status the upstream answered with, so an answer from anywhere else is not counted.</summary>
    private static int CountUpstreamSuccesses(BrokerSandbox user) => SharedFile.ReadLines(user.AuditLog)
        .Select(line => JsonDocument.Parse(line).RootElement)
        .Count(entry => entry.TryGetProperty("upstream_status", out var status) && status.GetInt32() == 200);

    /// <summary>Leaves the answers for the report of the job, which takes a missing file for a provider that was not called.</summary>
    private static async Task SaveAsync(string binding, string rows)
    {
        if (Environment.GetEnvironmentVariable(ResultsVariable) is { Length: > 0 } folder)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, $"{binding}.md"), rows + "\n", TestContext.Current.CancellationToken);
        }
    }

    private static string[] OptionsFrom(string[] names) => [.. names.SelectMany(name => new[] { "--option", name })];

    private static bool IsYesOrNo(JsonElement answer) => answer.ValueKind is JsonValueKind.True or JsonValueKind.False;

    private static bool IsOneOf(string[] options, JsonElement answer) =>
        answer.ValueKind == JsonValueKind.String && options.Contains(answer.GetString(), StringComparer.Ordinal);

    private static bool IsLevelOf(string[] levels, JsonElement answer) =>
        answer.ValueKind == JsonValueKind.Number && answer.GetDouble() >= 0 && answer.GetDouble() <= levels.Length - 1;

    private static string? TextOf(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) ? value.GetString() : null;
}
