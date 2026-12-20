using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Live;

/// <summary>
/// The same questions to an endpoint the user declared. It is a local server with a private certificate authority, so it needs
/// no key and runs every time.
/// </summary>
public class LiveEndpointTests
{
    [Fact]
    public async Task A_declared_endpoint_gives_a_typed_answer_to_every_kind_of_question()
    {
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority.IssueServerCertificate());
        var caFile = user.UserFile("ca.pem");
        await File.WriteAllTextAsync(caFile, authority.CertificatePem, TestContext.Current.CancellationToken);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin, caFile);

        await SampleQuestions.AskAsync(user, BrokerSandbox.Endpoint, () => user.AssertNothingLeaked(key));

        Assert.StartsWith("https://", upstream.Origin);
        Assert.Equal(6, upstream.Requests.Count);
        Assert.All(upstream.Requests, request =>
        {
            Assert.Equal(("POST", "/v1/systemone"), (request.Method, request.Target));
            Assert.Equal($"Bearer {key.Value}", request.Headers["Authorization"]);
        });
    }

    private static async Task<FakeUpstream> StartAsync(X509Certificate2 certificate)
    {
        var upstream = await FakeUpstream.StartAsync(certificate);
        upstream.Respond = Answer;
        return upstream;
    }

    /// <summary>Answers in the <c>systemone</c> format with the type the question asks for, and always picks the first option.</summary>
    private static FakeResponse Answer(RecordedRequest request)
    {
        using var body = JsonDocument.Parse(request.Body);
        var question = body.RootElement.GetProperty("questions").EnumerateObject().Single();
        var type = question.Value.GetProperty("type").GetString();
        object answer = type switch
        {
            "noul" => new { type, noul = 0.9 },
            "choice" => new { type, choice = question.Value.GetProperty("criteria").EnumerateObject().First().Name },
            "score" => new { type, score = 0.25 },
            _ => throw new InvalidOperationException($"Unknown type of question: {type}"),
        };
        return new FakeResponse(200, JsonSerializer.Serialize(new
        {
            model = "sample-model-1",
            answers = new Dictionary<string, object> { [question.Name] = answer },
            usage = new { input_tokens = SystemOne.InputTokens, output_tokens = 3 },
        }));
    }
}
