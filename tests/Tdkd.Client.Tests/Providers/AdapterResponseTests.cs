using System.Globalization;
using System.Text;
using Tdkd.Client.Decisions;
using Tdkd.Client.Providers;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Tests.Providers;

public class AdapterResponseTests
{
    private static readonly AnswerSource Source = new("sample-binding", "sample-dev");

    [Fact]
    public void Reads_the_documented_TypeSafe_response()
    {
        var body = ProviderFixture.Response(ProviderNames.TypeSafe);

        var choice = Read<ChoiceAnswer>(new TypeSafeAdapter("department"), Choice("billing", "technical", "sales"), body);
        var score = Read<ScoreAnswer>(new TypeSafeAdapter("frustration"), Score(3), body);
        var noul = Read<NoulAnswer>(new TypeSafeAdapter("is_urgent"), Requests.Noul(), body);

        Assert.Equal(("technical", 1.0), (choice.Answer, choice.P));
        Assert.Equal([new("billing", 0), new("technical", 1), new("sales", 0)], choice.Probabilities!);
        Assert.Equal((0.59, 0.59), (score.Answer, score.P));
        Assert.Equal([new("0", 0.41), new("1", 0.59), new("2", 0)], score.Probabilities!);
        Assert.Equal((true, 0.99), (noul.Answer, noul.P));
        Assert.All<DecisionAnswer>([choice, score, noul], answer =>
        {
            Assert.Equal("jev-1.14.0", answer.Model);
            Assert.Equal(("sample-binding", "sample-dev"), (answer.Provider, answer.Profile));
            Assert.Equal(new TokenUsage { InputTokens = 428, OutputTokens = 73 }, answer.Usage);
        });
    }

    [Fact]
    public void Reads_the_real_OpenRouter_response_and_keeps_the_model_it_names()
    {
        var answer = Read<NoulAnswer>(
            new OpenRouterAdapter("is_about_sky"), Requests.Noul(), ProviderFixture.Response(ProviderNames.OpenRouter));

        Assert.Equal((true, 1.0), (answer.Answer, answer.P));
        Assert.Equal("typesafe/jev-1.16-20261216", answer.Model);
        Assert.Equal(new TokenUsage { InputTokens = 278, OutputTokens = 23 }, answer.Usage);
    }

    [Fact]
    public void Reads_the_documented_OpenAI_response()
    {
        var answer = Read<NoulAnswer>(
            new OpenAiAdapter("damaged"), Requests.Noul(), ProviderFixture.Response(ProviderNames.OpenAi));

        Assert.Equal((true, 0.95, "gpt-6-luna"), (answer.Answer, answer.P, answer.Model));
        Assert.Equal(new TokenUsage { InputTokens = 42, OutputTokens = 0 }, answer.Usage);
    }

    [Fact]
    public void Reads_the_documented_Gemini_response_which_names_no_model()
    {
        var body = ProviderFixture.Response(ProviderNames.Gemini);

        var noul = Read<NoulAnswer>(new GeminiAdapter("is_defect"), Requests.Noul(), body);
        var choice = Read<ChoiceAnswer>(
            new GeminiAdapter("next_action"),
            Choice("instant_refund", "replacement_shipment", "troubleshooting_flow", "human_escalation"),
            body);
        var score = Read<ScoreAnswer>(new GeminiAdapter("churn_risk"), Score(4), body);

        Assert.Equal((true, 0.94), (noul.Answer, noul.P));
        Assert.Equal(("human_escalation", 0.76), (choice.Answer, choice.P));
        Assert.Equal((2.99, 0.99), (score.Answer, score.P));
        Assert.Equal("gemini-decision-2", noul.Model);
        Assert.Equal(new TokenUsage { InputTokens = 324, OutputTokens = 0 }, noul.Usage);
    }

    [Fact]
    public void Reads_the_documented_Vercel_response()
    {
        var body = ProviderFixture.Response(ProviderNames.VercelAiGateway);

        var noul = Read<NoulAnswer>(new VercelAiGatewayAdapter("damaged"), Requests.Noul(), body);
        var choice = Read<ChoiceAnswer>(new VercelAiGatewayAdapter("queue"), Choice("billing", "shipping"), body);
        var score = Read<ScoreAnswer>(new VercelAiGatewayAdapter("urgency"), Score(3), body);

        Assert.Equal((true, 0.95), (noul.Answer, noul.P));
        Assert.Equal(("shipping", 0.81), (choice.Answer, choice.P));
        Assert.Equal([new("billing", 0.19), new("shipping", 0.81)], choice.Probabilities!);
        Assert.Equal((1.3, 0.54), (score.Answer, score.P));
        Assert.Equal([new("0", 0.08), new("1", 0.54), new("2", 0.38)], score.Probabilities!);
        Assert.Equal("openai/gpt-6-luna-decisions", noul.Model);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reads_a_Cloudflare_response_with_or_without_the_REST_envelope(bool enveloped)
    {
        var plain = Encoding.UTF8.GetString(ProviderFixture.Response(ProviderNames.Cloudflare));
        var body = ProviderFixture.Bytes(
            enveloped ? $$"""{"result":{{plain}},"success":true,"errors":[],"messages":[]}""" : plain);

        var noul = Read<NoulAnswer>(new CloudflareAdapter("urgent"), Requests.Noul(), body);
        var choice = Read<ChoiceAnswer>(new CloudflareAdapter("team"), Choice("billing", "technical", "sales"), body);
        var score = Read<ScoreAnswer>(new CloudflareAdapter("severity"), Score(4), body);

        Assert.Equal((true, 0.97, "clef-2"), (noul.Answer, noul.P, noul.Model));
        Assert.Equal(("technical", 0.94), (choice.Answer, choice.P));
        Assert.Equal((2.8, 0.82), (score.Answer, score.P));
        Assert.Equal(new TokenUsage { InputTokens = 212, OutputTokens = 0 }, noul.Usage);
    }

    [Theory]
    [InlineData(ProviderNames.TypeSafe, """{"answers":{"answer":{"type":"refusal"}}}""")]
    [InlineData(ProviderNames.OpenRouter, """{"answers":{"answer":{"type":"refusal"}}}""")]
    [InlineData(ProviderNames.Cloudflare, """{"result":{"answers":{"answer":{"type":"refusal"}}}}""")]
    [InlineData(ProviderNames.OpenAi, """{"answers":[{"type":"refusal","name":"answer"}]}""")]
    [InlineData(ProviderNames.VercelAiGateway, """{"answers":[{"type":"refusal","name":"answer"}]}""")]
    [InlineData(ProviderNames.Gemini, """{"answers":{"answer":{"type":"refusal"}}}""")]
    [InlineData(ProviderNames.Gemini, """{"answers":{},"prompt_feedback":{"block_reason":"safety"}}""")]
    public void A_refusal_is_told_apart_from_a_broken_response(string provider, string body)
    {
        Assert.Throws<ModelRefusedException>(() => Read<NoulAnswer>(
            ProviderCatalog.FindBuiltIn(provider)!.Adapter, Requests.Noul(), ProviderFixture.Bytes(body)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>sample</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"answers":null}""")]
    [InlineData("""{"answers":{}}""")]
    [InlineData("""{"answers":{"other":{"type":"noul","noul":0.9}}}""")]
    [InlineData("""{"answers":{"answer":{"noul":0.9}}}""")]
    [InlineData("""{"answers":{"answer":{"type":"score","score":1}}}""")]
    [InlineData("""{"answers":{"answer":{"type":"noul"}}}""")]
    [InlineData("""{"answers":{"answer":{"type":"noul","noul":"0.9"}}}""")]
    [InlineData("""{"answers":{"answer":{"type":"noul","noul":1.5}}}""")]
    [InlineData("""{"answers":{"answer":{"type":"noul","noul":-1}}}""")]
    [InlineData("""{"answers":{"answer":{"type":"noul","noul":1e999}}}""")]
    public void A_System_One_body_without_a_usable_answer_is_an_error(string body)
    {
        Assert.Throws<UpstreamAnswerException>(
            () => Read<NoulAnswer>(new TypeSafeAdapter(), Requests.Noul(), ProviderFixture.Bytes(body)));
    }

    [Theory]
    [InlineData("""{"answers":{}}""")]
    [InlineData("""{"answers":[]}""")]
    [InlineData("""{"answers":["sample"]}""")]
    [InlineData("""{"answers":[{"type":"predicate","name":null,"probability":0.9}]}""")]
    [InlineData("""{"answers":[{"type":"noul","name":"answer","noul":0.9}]}""")]
    [InlineData("""{"answers":[{"type":"predicate","name":"answer"}]}""")]
    [InlineData("""{"answers":[{"type":"predicate","name":"answer","probability":2}]}""")]
    public void An_OpenAI_body_without_a_usable_answer_is_an_error(string body)
    {
        Assert.Throws<UpstreamAnswerException>(
            () => Read<NoulAnswer>(new OpenAiAdapter(), Requests.Noul(), ProviderFixture.Bytes(body)));
    }

    [Fact]
    public void A_choice_outside_the_options_and_a_score_outside_the_scale_are_errors()
    {
        var adapter = new TypeSafeAdapter();

        Assert.Throws<UpstreamAnswerException>(() => adapter.ParseResponse(
            Choice("a", "b"), Source, """{"answers":{"answer":{"type":"choice","choice":"c"}}}"""u8));
        Assert.Throws<UpstreamAnswerException>(() => adapter.ParseResponse(
            Score(3), Source, """{"answers":{"answer":{"type":"score","score":3}}}"""u8));
    }

    [Theory]
    [InlineData("""{"a":0.05,"b":0.95}""")]
    [InlineData("""{"a":0.45,"b":0.55}""")]
    [InlineData("""{"a":1,"b":1}""")]
    [InlineData("""{"a":0.2,"b":0.1}""")]
    public void A_choice_that_contradicts_its_own_probabilities_is_an_error(string probabilities)
    {
        var body = Body("choice", "\"a\"", probabilities);

        Assert.Throws<UpstreamAnswerException>(
            () => new TypeSafeAdapter().ParseResponse(Choice("a", "b"), Source, body));
    }

    [Theory]
    [InlineData("0", """{"0":0,"1":1,"2":0}""")]
    [InlineData("1.5", """{"0":0,"1":1,"2":0}""")]
    [InlineData("1", """{"0":0.2,"1":0.1,"2":0.1}""")]
    [InlineData("1", """{"0":1,"1":1,"2":1}""")]
    public void A_score_that_contradicts_its_own_probabilities_is_an_error(string score, string probabilities)
    {
        var body = Body("score", score, probabilities);

        Assert.Throws<UpstreamAnswerException>(
            () => new TypeSafeAdapter().ParseResponse(Score(3), Source, body));
    }

    /// <summary>Providers round to two decimals, and a tie is broken by the order of the names.</summary>
    [Theory]
    [InlineData("""{"a":0.5,"b":0.5,"c":0}""")]
    [InlineData("""{"a":0.33,"b":0.33,"c":0.33}""")]
    [InlineData("""{"a":0.34,"b":0.34,"c":0.33}""")]
    [InlineData("""{"a":0.49,"b":0.5,"c":0.01}""")]
    [InlineData("""{"a":0.9999,"b":0.0001,"c":0.0001}""")]
    [InlineData("""{"a":0.6}""")]
    [InlineData("""{"b":0.4}""")]
    public void A_choice_with_rounded_tied_or_missing_probabilities_is_accepted(string probabilities)
    {
        var body = Body("choice", "\"a\"", probabilities);

        Assert.Equal("a", Read<ChoiceAnswer>(new TypeSafeAdapter(), Choice("a", "b", "c"), body).Answer);
    }

    /// <summary>The first three are examples in the documentation of Gemini, OpenAI and TypeSafe.</summary>
    [Theory]
    [InlineData(1.12, """{"0":0.03,"1":0.83,"2":0.15}""")]
    [InlineData(1.1, """{"0":0.1,"1":0.7,"2":0.2}""")]
    [InlineData(0.59, """{"0":0.41,"1":0.59,"2":0}""")]
    [InlineData(1, """{"0":0.33,"1":0.33,"2":0.33}""")]
    [InlineData(1.5, """{"1":0.5}""")]
    public void A_score_with_rounded_or_missing_probabilities_is_accepted(double score, string probabilities)
    {
        var body = Body("score", score.ToString(CultureInfo.InvariantCulture), probabilities);

        Assert.Equal(score, Read<ScoreAnswer>(new TypeSafeAdapter(), Score(3), body).Answer);
    }

    /// <summary>With many options, rounding alone moves the sum far away from 1.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(0.01)]
    public void The_rounding_of_many_options_is_not_taken_for_a_contradiction(double each)
    {
        var names = Enumerable.Range(0, 255).Select(number => $"option {number}").ToArray();
        var builder = new AnswerBuilder(Choice(names), Source, "sample-model-1", null);

        Assert.Equal(names[0], builder.Choice(names[0], names.ToDictionary(name => name, _ => each)).Answer);
    }

    [Fact]
    public void Probabilities_and_usage_stay_absent_when_the_provider_omits_them()
    {
        var body = """{"answers":{"answer":{"type":"choice","choice":"a","confidence":0.9}}}"""u8;

        var answer = new OpenRouterAdapter().ParseResponse(Choice("a", "b") with { Model = "sample-model-1" }, Source, body);

        Assert.Null(answer.P);
        Assert.Null(answer.Probabilities);
        Assert.Null(answer.Usage);
        Assert.Equal("sample-model-1", answer.Model);
    }

    [Theory]
    [InlineData("""{"answers":{"answer":{"type":"noul","noul":0.5}}}""", true)]
    [InlineData("""{"answers":{"answer":{"type":"noul","noul":0.49}}}""", false)]
    public void A_noul_is_true_from_one_half(string body, bool expected)
    {
        Assert.Equal(expected, Read<NoulAnswer>(new TypeSafeAdapter(), Requests.Noul(), ProviderFixture.Bytes(body)).Answer);
    }

    private static byte[] Body(string type, string answer, string probabilities) => ProviderFixture.Bytes(
        $$"""{"answers":{"answer":{"type":"{{type}}","{{type}}":{{answer}},"probabilities":{{probabilities}} } } }""");

    private static T Read<T>(IProviderAdapter adapter, DecisionRequest request, byte[] body)
        where T : DecisionAnswer => Assert.IsType<T>(adapter.ParseResponse(request, Source, body));

    private static DecisionRequest Choice(params string[] names) =>
        Requests.Choice("Sample?", "sample", [.. names.Select(name => new DecisionOption(name))]);

    private static DecisionRequest Score(int levels) =>
        Requests.Score("Sample?", "sample", [.. Enumerable.Range(0, levels).Select(level => new DecisionOption($"level {level}"))]);
}
