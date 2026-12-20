using System.Text.Json;
using Tdkd.Client.Commands;
using Tdkd.Client.Decisions;
using Tdkd.Client.Providers;
using Tdkd.Client.Tests.Transport;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;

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
        Assert.All(
            ["SKILL.md", "references/request-design.md"],
            file => Assert.Contains(Usage, File.ReadAllText(RepositoryRoot.PathOf("skills", "tdkd", file))));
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

    private static JsonElement Serialize(ProviderModels models) => JsonSerializer.SerializeToElement(
        new ModelList { Providers = [models] }, DecisionJsonContext.Default.ModelList)
        .GetProperty("providers")[0];
}
