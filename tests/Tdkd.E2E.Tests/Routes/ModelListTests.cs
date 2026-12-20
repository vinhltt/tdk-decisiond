using System.Text.Json.Nodes;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Routes;

/// <summary>
/// With a list of models, the broker passes on only bodies whose fields it knows. The client writes them, and both are released
/// together, so every question of the client must get past that check.
/// </summary>
/// <remarks>
/// No test calls a real provider. Each binding has a budget of zero, and the broker looks at the model before the budget, so a
/// question it would pass on ends with "budget used up".
/// </remarks>
public class ModelListTests
{
    private static readonly string[][] EveryKind =
    [
        ["is", "--question", "Is this a sample?"],
        ["choose", "--question", "Which one?", "--option", "a=The first", "--option", "b"],
        ["score", "--question", "How much?", "--option", "low=Can wait", "--option", "high"],
    ];

    /// <summary>The model that the client names when the user names none.</summary>
    private static readonly Dictionary<string, string> Models = new()
    {
        [ProviderNames.TypeSafe] = "jev-1.16.0",
        [ProviderNames.OpenRouter] = "typesafe/jev-1.16",
        [ProviderNames.OpenAi] = "gpt-6-luna",
        [ProviderNames.Gemini] = "gemini-decision-2",
        [ProviderNames.VercelAiGateway] = "typesafe-ai/jev-1.16.0",
        [ProviderNames.Cloudflare] = "@cf/cloudflare/clef-2",
        ["systemone"] = "sample-model-1",
        ["openai-decisions"] = "sample-model-1",
        ["gemini-decisions"] = "sample-model-1",
    };

    public static TheoryData<string> Bindings => [.. Models.Keys];

    [Theory]
    [MemberData(nameof(Bindings))]
    public async Task Every_question_of_the_client_gets_past_a_list_of_models(string name)
    {
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(BrokerSandbox.Profile);
        var binding = ProviderNames.IsBuiltIn(name) ? name : BrokerSandbox.Endpoint;
        if (ProviderNames.IsBuiltIn(name))
        {
            string[] account = name == ProviderNames.Cloudflare ? ["--account-id", "sample-account"] : [];
            await user.RunVaultCommandAsync(
                ["key", "add", "--profile", BrokerSandbox.Profile, "--provider", name, .. account],
                PtyStep.TypeFile("(not shown while you type): ", user.FileWith(SentinelKey.Create())));
        }
        else
        {
            await user.AddEndpointAsync(BrokerSandbox.Profile, binding, "https://gateway.sample.example", format: name);
        }

        string[] target = ["--profile", BrokerSandbox.Profile, "--provider", binding];
        await user.RunVaultCommandAsync(["model", "allow", Models[name], .. target]);
        await user.RunVaultCommandAsync(["budget", "set", .. target, "--requests-per-day", "0"]);
        await user.UnlockAsync();

        foreach (var question in EveryKind)
        {
            var answer = await user.RunClientAsync([.. question, "--provider", binding]);
            Assert.True(
                answer.ExitCode == ExitCodes.BudgetExhausted, $"{question[0]} ended with {answer.ExitCode}: {answer.StandardError}");
        }

        var otherModel = await user.RunClientAsync([.. EveryKind[0], "--provider", binding, "--model", "sample-model-2"]);
        Assert.Equal(ExitCodes.NotAllowed, otherModel.ExitCode);
    }

    /// <summary>An agent can edit the settings, but every unlock takes the list from the vault.</summary>
    [Fact]
    public async Task Editing_the_settings_does_not_change_the_list()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync(
            ["model", "allow", "sample-model-1", "--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint]);
        await user.UnlockAsync();

        await File.WriteAllTextAsync(
            user.ConfigFile,
            $$"""
            {
              "schema_version": 1, "default_profile": "{{BrokerSandbox.Profile}}", "allowed_models": ["sample-model-2"],
              "profiles": { "{{BrokerSandbox.Profile}}": { "allowed_models": ["sample-model-2"] } },
              "endpoints": [{ "name": "{{BrokerSandbox.Endpoint}}", "allowed_models": null }]
            }
            """,
            TestContext.Current.CancellationToken);
        await AssertOnlyTheFirstModelIsAllowedAsync();
        await user.UnlockAsync();
        await AssertOnlyTheFirstModelIsAllowedAsync();
        Assert.Equal(2, upstream.Requests.Count);

        async Task AssertOnlyTheFirstModelIsAllowedAsync()
        {
            Assert.Equal(ExitCodes.NotAllowed, (await user.AskAsync("--model", "sample-model-2")).ExitCode);
            Assert.Equal(ExitCodes.Success, (await user.AskAsync("--model", "sample-model-1")).ExitCode);
        }
    }

    [Fact]
    public async Task A_second_list_of_models_in_the_body_is_refused()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync(
            ["model", "allow", "sample-model-1", "--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint]);
        await user.UnlockAsync();
        using var connection = user.Connect();

        var refused = await connection.ForwardAsync(body: """{"model":"sample-model-1","models":["sample-model-2"]}""");
        var passed = await connection.ForwardAsync(body: """{"model":"sample-model-1","state":"sample","questions":{}}""");

        Assert.Equal((403, BrokerErrorCodes.ModelNotAllowed), (refused.Status, refused.Error));
        Assert.Equal((200, null), (passed.Status, passed.Error));
        Assert.Single(upstream.Requests);
        var entry = JsonNode.Parse(SharedFile.ReadLines(user.AuditLog)[^2])!;
        Assert.Equal(BrokerErrorCodes.ModelNotAllowed, (string?)entry["error"]);
    }
}
