using System.Text.Json.Nodes;
using Tdkd.Client.Decisions;
using Tdkd.Client.Providers;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Tests.Providers;

public class AdapterRequestTests
{
    /// <summary>Every question of the documented examples, with the adapter that has to write it the same way.</summary>
    private static readonly (string Provider, string Question, Func<string, IProviderAdapter> Create, DecisionRequest Request)[] Documented =
    [
        (ProviderNames.TypeSafe, "department", name => new TypeSafeAdapter(name), Requests.Choice(
            "Which team should handle this", "sample",
            new("billing", "Payment or subscription issues"),
            new("technical", "Bugs or integration problems"),
            new("sales", "Pricing or account questions"))),
        (ProviderNames.TypeSafe, "frustration", name => new TypeSafeAdapter(name), Requests.Score(
            "How frustrated the customer appears", "sample",
            new("Calm, just stating facts"), new("Frustrated but civil"), new("Very angry, strong language"))),
        (ProviderNames.TypeSafe, "is_urgent", name => new TypeSafeAdapter(name),
            Requests.Noul("The message conveys urgency or time-sensitivity")),

        (ProviderNames.OpenRouter, "is_about_sky", name => new OpenRouterAdapter(name),
            Requests.Noul("Is this statement about the sky?")),

        (ProviderNames.OpenAi, "damaged", name => new OpenAiAdapter(name),
            Requests.Noul("Does the customer report a damaged item?")),

        (ProviderNames.Gemini, "is_defect", name => new GeminiAdapter(name),
            Requests.Noul("Does `message` describe a hardware defect?")),
        (ProviderNames.Gemini, "next_action", name => new GeminiAdapter(name), Requests.Choice(
            "What is the right resolution given `tier` and `order`?", "sample",
            new("instant_refund", "Refund without return. Low value or clear fault."),
            new("replacement_shipment", "Ship a replacement. Customer returns the original."),
            new("troubleshooting_flow", "The issue may be fixable by the customer."),
            new("human_escalation"))),
        (ProviderNames.Gemini, "churn_risk", name => new GeminiAdapter(name), Requests.Score(
            "How likely is the customer to churn if the issue is not resolved now?", "sample",
            new("No churn signal"), new("Mild frustration"), new("Mentions alternatives"), new("Threatens to cancel"))),

        (ProviderNames.VercelAiGateway, "damaged", name => new VercelAiGatewayAdapter(name),
            Requests.Noul("Does the customer report a damaged item?")),
        (ProviderNames.VercelAiGateway, "queue", name => new VercelAiGatewayAdapter(name), Requests.Choice(
            "Which team should handle this ticket?", "sample",
            new("billing", "Refunds and payments"), new("shipping", "Delivery and damaged items"))),
        (ProviderNames.VercelAiGateway, "urgency", name => new VercelAiGatewayAdapter(name), Requests.Score(
            "How urgent is this ticket?", "sample", new("low"), new("medium"), new("high"))),

        (ProviderNames.Cloudflare, "urgent", name => new CloudflareAdapter(name),
            Requests.Noul("Is this support request urgent?")),
        (ProviderNames.Cloudflare, "team", name => new CloudflareAdapter(name), Requests.Choice(
            "Which team should handle this request?", "sample",
            new("billing", "Payments, invoices, and refunds"),
            new("technical", "Outages, errors, and configuration"),
            new("sales", "Plans and upgrades"))),
        (ProviderNames.Cloudflare, "severity", name => new CloudflareAdapter(name), Requests.Score(
            "How severe is the customer impact?", "sample",
            new("No impact"), new("Minor"), new("Major"), new("Critical"))),
    ];

    public static TheoryData<string, string> DocumentedQuestions =>
        [.. Documented.Select(row => new TheoryDataRow<string, string>(row.Provider, row.Question))];

    [Theory]
    [MemberData(nameof(DocumentedQuestions))]
    public void A_question_is_written_like_the_documented_example(string provider, string question)
    {
        var (_, _, create, request) = Documented.Single(row => row.Provider == provider && row.Question == question);

        var body = BodyOf(create(question).BuildRequest(request));

        AssertSame(QuestionIn(ProviderFixture.Request(provider), question), QuestionIn(body, question));
    }

    [Fact]
    public void A_whole_OpenRouter_request_equals_the_one_that_worked()
    {
        var request = Requests.Noul("Is this statement about the sky?", "The sky is blue.");

        AssertSame(
            ProviderFixture.Request(ProviderNames.OpenRouter),
            BodyOf(new OpenRouterAdapter("is_about_sky").BuildRequest(request)));
    }

    [Fact]
    public void A_whole_OpenAI_request_equals_the_documented_one()
    {
        var request = Requests.Noul(
            "Does the customer report a damaged item?", "The package arrived with a broken screen.");

        AssertSame(
            ProviderFixture.Request(ProviderNames.OpenAi), BodyOf(new OpenAiAdapter("damaged").BuildRequest(request)));
    }

    [Theory]
    [InlineData(ProviderNames.TypeSafe, "/v1/systemone", "jev-1.16.0")]
    [InlineData(ProviderNames.OpenRouter, "/api/v1/decisions", "typesafe/jev-1.16")]
    [InlineData(ProviderNames.OpenAi, "/v1/decisions", "gpt-6-luna")]
    [InlineData(ProviderNames.Gemini, "/v1beta/decisions", "gemini-decision-2")]
    [InlineData(ProviderNames.VercelAiGateway, "/v1/decisions", "typesafe-ai/jev-1.16.0")]
    [InlineData(ProviderNames.Cloudflare, "/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2", "clef-2")]
    public void Each_provider_has_its_path_and_a_pinned_default_model(string provider, string path, string model)
    {
        var request = ProviderCatalog.FindBuiltIn(provider)!.Adapter.BuildRequest(Requests.Noul());

        Assert.Equal(("POST", path), (request.Method, request.Path));
        Assert.Equal(model, (string?)BodyOf(request)["model"]);
    }

    [Fact]
    public void Every_built_in_provider_has_an_adapter()
    {
        Assert.Equal(ProviderNames.All, ProviderCatalog.BuiltIn.Select(row => row.Name));
    }

    [Theory]
    [InlineData(WireFormat.SystemOne)]
    [InlineData(WireFormat.OpenAiDecisions)]
    [InlineData(WireFormat.GeminiDecisions)]
    public void A_declared_endpoint_gets_a_path_that_the_broker_opens_for_its_format(WireFormat format)
    {
        var request = ProviderCatalog.ForEndpoint(format).Adapter.BuildRequest(Requests.Noul());

        Assert.Contains(new RouteTemplate(request.Method, request.Path), WireFormats.EndpointRoutes(format));
    }

    [Fact]
    public void A_named_model_replaces_the_default()
    {
        Assert.All(
            ProviderCatalog.BuiltIn.Where(row => row.Name != ProviderNames.Cloudflare),
            row => Assert.Equal(
                "sample-model-1", (string?)BodyOf(row.Adapter.BuildRequest(Requests.Noul(model: "sample-model-1")))["model"]));
    }

    [Theory]
    [InlineData("@cf/cloudflare/clef-2")]
    [InlineData("clef-2")]
    public void Cloudflare_accepts_both_names_of_the_model_in_its_path(string model)
    {
        var request = new CloudflareAdapter().BuildRequest(Requests.Noul(model: model));

        Assert.Equal("clef-2", (string?)BodyOf(request)["model"]);
    }

    [Fact]
    public void Cloudflare_refuses_a_model_that_its_path_does_not_name()
    {
        var failure = Assert.Throws<ClientException>(
            () => new CloudflareAdapter().BuildRequest(Requests.Noul(model: "sample-model-1")));

        Assert.Equal(ExitCodes.NotAllowed, failure.ExitCode);
    }

    [Theory]
    [InlineData(ProviderNames.TypeSafe)]
    [InlineData(ProviderNames.OpenRouter)]
    [InlineData(ProviderNames.Cloudflare)]
    public void System_One_providers_get_structured_content_as_it_is(string provider)
    {
        var request = Requests.Noul() with { State = Requests.Json("""{"plan":["a",1,null]}""") };

        var body = BodyOf(ProviderCatalog.FindBuiltIn(provider)!.Adapter.BuildRequest(request));

        AssertSame(JsonNode.Parse("""{"plan":["a",1,null]}""")!, body["state"]!);
    }

    [Theory]
    [InlineData(ProviderNames.Gemini)]
    [InlineData(ProviderNames.OpenAi)]
    [InlineData(ProviderNames.VercelAiGateway)]
    public void Providers_that_take_text_get_structured_content_as_JSON_text(string provider)
    {
        var request = Requests.Noul() with { State = Requests.Json("""["a",{"b":1}]""") };

        var body = BodyOf(ProviderCatalog.FindBuiltIn(provider)!.Adapter.BuildRequest(request));

        Assert.Equal("""["a",{"b":1}]""", (string?)body["input"]);
    }

    [Fact]
    public void A_level_keeps_its_name_when_it_also_has_a_description()
    {
        var request = Requests.Score("Sample?", "sample", new("low", "Can wait"), new("high"));

        var systemOne = BodyOf(new TypeSafeAdapter().BuildRequest(request))["questions"]!["answer"]!["criteria"]!;
        var openAi = BodyOf(new OpenAiAdapter().BuildRequest(request))["questions"]![0]!["levels"]!;

        AssertSame(JsonNode.Parse("""["low: Can wait","high"]""")!, systemOne);
        AssertSame(JsonNode.Parse("""[{"label":"low","description":"Can wait"},{"label":"high"}]""")!, openAi);
    }

    [Fact]
    public void A_System_One_option_without_a_description_is_null()
    {
        var request = Requests.Choice("Sample?", "sample", new("a"), new("b", "When it is b"));

        var criteria = BodyOf(new TypeSafeAdapter().BuildRequest(request))["questions"]!["answer"]!["criteria"]!;

        AssertSame(JsonNode.Parse("""{"a":null,"b":"When it is b"}""")!, criteria);
    }

    private static JsonNode BodyOf(UpstreamRequest request) => JsonNode.Parse(request.Body.Span)!;

    private static JsonNode QuestionIn(JsonNode body, string name) => body["questions"] switch
    {
        JsonArray list => list.Single(item => (string?)item!["name"] == name)!,
        var map => map![name]!,
    };

    private static void AssertSame(JsonNode expected, JsonNode actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected {expected.ToJsonString()} but got {actual.ToJsonString()}");
}
