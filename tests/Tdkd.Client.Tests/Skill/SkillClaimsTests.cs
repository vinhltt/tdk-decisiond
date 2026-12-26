using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tdkd.Client.Batch;
using Tdkd.Client.Commands;
using Tdkd.Client.Decisions;
using Tdkd.Client.Fallback;
using Tdkd.Client.Providers;
using Tdkd.Client.Tests.Transport;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Skill;

/// <summary>Checks the statements of the skill about answers and about the output of commands against the code that produces them.</summary>
public class SkillClaimsTests
{
    private static readonly AnswerSource Source = new("sample-provider", "sample-profile");

    private static readonly DecisionRequest Choice = new()
    {
        Kind = DecisionKind.Choice,
        Question = "Which fits?",
        State = RequestInput.TextState("sample"),
        Options = [new DecisionOption("first"), new DecisionOption("second"), new DecisionOption("third")],
    };

    [Fact]
    public void A_noul_reports_the_probability_that_the_statement_is_true_even_when_it_answers_false()
    {
        var answer = new AnswerBuilder(Choice, Source, "sample-model", null).Noul(0.05);

        Assert.False(answer.Answer);
        Assert.Equal(0.05, answer.P);
    }

    [Fact]
    public void A_noul_answers_true_from_one_half()
    {
        var builder = new AnswerBuilder(Choice, Source, "sample-model", null);

        Assert.True(builder.Noul(0.5).Answer);
        Assert.False(builder.Noul(0.49).Answer);
    }

    [Fact]
    public void A_choice_reports_the_probability_of_the_chosen_option_and_none_when_the_provider_gives_none()
    {
        var builder = new AnswerBuilder(Choice, Source, "sample-model", null);
        var reported = new Dictionary<string, double> { ["first"] = 0.2, ["second"] = 0.7, ["third"] = 0.1 };

        Assert.Equal(0.7, builder.Choice("second", reported).P);
        Assert.Null(builder.Choice("second", new Dictionary<string, double>()).P);
    }

    [Fact]
    public void A_score_reports_the_probability_of_the_most_likely_level_and_not_of_the_answer()
    {
        var builder = new AnswerBuilder(Choice, Source, "sample-model", null);
        var reported = new Dictionary<string, double> { ["0"] = 0.3, ["1"] = 0.1, ["2"] = 0.6 };

        var answer = builder.Score(1.3, reported);

        Assert.Equal(1.3, answer.Answer);
        Assert.Equal(0.6, answer.P);
    }

    [Fact]
    public void A_provider_without_allowed_models_allows_any_and_an_empty_list_allows_none()
    {
        var any = Serialize(new ProviderModels { Provider = "sample-provider" });
        var none = Serialize(new ProviderModels { Provider = "sample-provider", AllowedModels = [] });

        Assert.False(any.TryGetProperty("allowed_models", out _));
        Assert.Equal(0, none.GetProperty("allowed_models").GetArrayLength());
    }

    [Fact]
    public async Task The_usage_that_the_skill_explains_is_what_the_status_prints()
    {
        using var harness = new ClientHarness();
        await using var broker = await FakeBroker.StartAsync(harness.UserSocket);
        var binding = FakeBroker.Binding(ProviderNames.OpenRouter);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", binding with
        {
            Budget = binding.Budget with
            {
                RequestsUsed = 12, RequestsLimit = 200, InputTokensUsed = 3000, InputTokensLimit = 500000,
            },
        }));

        const string Usage = "used today: 12 of 200 requests, 3000 of 500000 input tokens";
        Assert.Contains(Usage, harness.Run("status").Output);
        Assert.All(["SKILL.md", "references/request-design.md"], file => Assert.Contains(Usage, Read(file)));
    }

    /// <summary>The skill decides by these words whether another model answered, and whether a command may be repeated.</summary>
    [Fact]
    public async Task The_output_with_a_list_of_models_has_the_words_that_the_skill_looks_for()
    {
        using var harness = new ClientHarness();
        harness.WriteConfig(
            """{"default_profile":"sample-dev","model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample-1"},{"provider":"openrouter","model":"sample-2"}]}]}""");
        await using var broker = await FakeBroker.StartAsync(harness.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter)));
        broker.Forward = _ => new FakeResponse(403, "{}");

        var status = harness.Run("status");
        var models = harness.Run("models");
        var failed = harness.Run("is", "--question", "Sample?");
        broker.Forward = _ => broker.Forwarded.Count % 2 == 1 ? new FakeResponse(403, "{}") : FakeBroker.Noul(0.9);
        var answered = harness.Run("is", "--question", "Sample?");

        Assert.Contains("models of sample-dev, in the order to ask:", status.Output);
        Assert.Contains("`models of <name>, in the order to ask:`", Read("SKILL.md"));
        Assert.Contains("\"model_order\":", models.Output);
        Assert.Contains("`model_order`", Read("references/request-design.md"));
        Assert.Contains("no model in the list of the profile", failed.Error.TrimEnd().Split('\n')[^1]);
        Assert.Contains("`no model in the list of the profile`", Read("references/errors.md"));
        Assert.Contains("\"fallback_from\":[{", answered.Output);
        Assert.Contains("\"reason\":", answered.Output);
        Assert.Contains("- `fallback_from`: ", Read("SKILL.md"));
    }

    /// <summary>The skill tells by these words which questions of a batch have no answer, and what to do about them.</summary>
    [Fact]
    public async Task The_output_of_a_batch_has_the_words_that_the_skill_looks_for()
    {
        using var harness = new ClientHarness();
        harness.WriteConfig("""{"default_profile":"sample-dev","rate_limits":{"max_parallel":1}}""");
        await using var broker = await FakeBroker.StartAsync(harness.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter)));
        broker.Forward = _ => broker.Forwarded.Count == 1 ? FakeBroker.Noul(0.9) : new FakeResponse(401, "{}");

        var result = harness.RunWithInput(
            string.Join('\n', new[] { "a", "b", "c" }.Select(id => $$"""{"id":"{{id}}","kind":"noul","question":"Sample?","state":"sample"}""")),
            "decide-batch");

        Assert.Equal(ExitCodes.BatchIncomplete, result.ExitCode);
        Assert.Contains("{\"id\":\"a\",\"answer\":{\"kind\":\"noul\"", result.Output);
        Assert.Contains("{\"id\":\"b\",\"error\":{\"exit_code\":41,\"reason\":\"unauthorized\",\"message\":", result.Output);
        Assert.Contains("\"reason\":\"not_sent\"", result.Output);
        var design = Read("references/request-design.md");
        Assert.Contains("\"error\":{\"exit_code\":40,\"reason\":\"rate_limited\",\"message\":", design);
        Assert.Contains("44 that only some were", design);
        Assert.Contains("never a no", Read("SKILL.md"));
    }

    [Fact]
    public void Every_reason_that_the_skill_explains_is_one_that_a_batch_prints()
    {
        var section = Read("references/errors.md").Split("## When a batch gives no answer to a question")[1].Split("\n## ")[0];
        var explained = section.Split('\n').Where(line => line.StartsWith("- `", StringComparison.Ordinal))
            .SelectMany(line => Regex.Matches(line.Split(':')[0], "`([a-z_]+)`").Select(match => match.Groups[1].Value))
            .ToList();
        var known = new[] { typeof(BatchReason), typeof(FallbackReason) }
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.Contains(BatchReason.NotSent, explained);
        Assert.Contains(BatchReason.OutOfTime, explained);
        Assert.Empty(explained.Except(known));
    }

    /// <summary>The times that the skill gives an agent are the ones after which the program gives up.</summary>
    [Fact]
    public void The_times_in_the_skill_are_those_of_the_program()
    {
        var design = Read("references/request-design.md");

        Assert.Contains($"Nothing is sent later than {SendWindow.Length.TotalSeconds} seconds after the start", design);
        Assert.Contains(
            $"sends nothing later than {SendWindow.BatchLength.TotalSeconds} seconds after the start and ends within "
            + $"{BatchRun.MaxDuration.TotalSeconds} seconds",
            design);
        Assert.Contains($"A batch has 1 to {BatchInput.MaxQuestions} questions", design);
        Assert.Equal(6, RequestPacer.MaxPausesInRow);
        Assert.Contains("After six pauses in a row without an answer it gives up.", design);
        Assert.True(BatchRun.MaxDuration < TimeSpan.FromMinutes(10));
        Assert.Contains("of 10 minutes for a batch", Read("SKILL.md"));
    }

    /// <summary>A single command does not wait out a long pause, which decides how an agent goes on.</summary>
    [Theory]
    [InlineData(30, 4)]
    [InlineData(31, 1)]
    public async Task A_single_command_waits_only_for_the_pauses_that_the_skill_names(int seconds, int attempts)
    {
        using var harness = new ClientHarness();
        harness.WriteConfig("""{"default_profile":"sample-dev"}""");
        await using var broker = await FakeBroker.StartAsync(harness.UserSocket);
        broker.Forward = _ => new FakeResponse(429, "{}")
        {
            Headers = new Dictionary<string, string> { ["Retry-After"] = $"{seconds}" },
        };

        Assert.Equal(ExitCodes.UpstreamFailed, harness.Run("is", "--question", "Sample?").ExitCode);

        Assert.Equal(attempts, broker.Forwarded.Count);
        Assert.Contains(
            "It waits 1, 2 and 4 seconds, or as long as the provider asks, up to 30 seconds.", Read("references/request-design.md"));
    }

    [Fact]
    public async Task A_refused_model_is_not_blamed_on_the_key_alone()
    {
        using var harness = new ClientHarness();
        harness.WriteConfig("""{"default_profile":"sample-dev"}""");
        await using var broker = await FakeBroker.StartAsync(harness.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter)));
        broker.Forward = _ => new FakeResponse(403, "{}");

        var result = harness.Run("is", "--question", "Sample?");

        Assert.Equal(ExitCodes.UpstreamAuthRejected, result.ExitCode);
        Assert.Contains("refuses this key or this model", result.Error);
        var row = Read("references/errors.md").Split('\n').Single(line => line.StartsWith("| 41 |", StringComparison.Ordinal));
        Assert.Contains("the provider may refuse the key or only this model", row);
    }

    [Fact]
    public void A_kept_file_is_explained_with_both_reasons_and_the_force_option_says_the_same()
    {
        using var harness = new ClientHarness();
        ClientHarness.WriteFile(Path.Combine(harness.WorkingDirectory, ".agents", "skills", "tdkd", "SKILL.md"), "sample\n");

        var kept = harness.Run("skill", "install", "--agent", "agents");
        var help = harness.Run("skill", "install", "--help");

        Assert.Contains("edited by hand", kept.Error);
        Assert.Contains("another version of tdkd", kept.Error);
        Assert.Contains("edited by hand", help.Output);
        Assert.Contains("another version of tdkd", help.Output);
    }

    private static string Read(string file) => File.ReadAllText(RepositoryRoot.PathOf("skills", "tdkd", file));

    private static JsonElement Serialize(ProviderModels models) => JsonSerializer.SerializeToElement(
        new ModelList { Providers = [models] }, DecisionJsonContext.Default.ModelList)
        .GetProperty("providers")[0];
}
