using System.IO.Compression;
using System.Text;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.CustomEndpoint;

/// <summary>An upstream repeats the key it was sent, as a server in debug mode or a careless error message does.</summary>
public class RepeatedKeyTests
{
    [Theory]
    [InlineData(200, "as it is")]
    [InlineData(401, "as it is")]
    [InlineData(500, "as it is")]
    [InlineData(200, "escaped")]
    [InlineData(400, "escaped")]
    [InlineData(400, "one character escaped")]
    [InlineData(200, "as a property name")]
    [InlineData(400, "not JSON")]
    [InlineData(400, "escaped, after a byte order mark")]
    [InlineData(400, "escaped, next to half a character")]
    [InlineData(400, "escaped, in a JSON text inside JSON")]
    [InlineData(200, "escaped, in a stream of events")]
    public async Task An_answer_with_the_key_in_it_is_withheld(int status, string form)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        upstream.Respond = request => new FakeResponse(status, BodyWith(request.Headers["Authorization"], form));
        using var connection = user.Connect();

        var answer = await user.AskAsync();
        var (forwardStatus, error, body) = await connection.ForwardAsync();

        Assert.Equal(ExitCodes.UpstreamFailed, answer.ExitCode);
        Assert.Contains("upstream_response_withheld", answer.StandardError);
        Assert.Equal((502, BrokerErrorCodes.UpstreamResponseWithheld), (forwardStatus, error));
        Assert.False(LeakScan.IsIn(key, Encoding.UTF8.GetBytes(body)));
        Assert.Equal(2, upstream.Requests.Count);
        user.AssertNothingLeaked(key);
    }

    [Fact]
    public async Task An_answer_with_only_the_hint_of_the_key_is_passed_on()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        upstream.Respond = _ => new FakeResponse(
            400, ErrorBody($"The key sk-sample-...{key.Value[^4..]} cannot do this"));

        var answer = await user.AskAsync();

        Assert.Equal(ExitCodes.UpstreamRequestRejected, answer.ExitCode);
        Assert.Contains(key.Value[^4..], answer.StandardError);
    }

    [Theory]
    [InlineData(400, "Content-Type", "application/json; sample={key}")]
    [InlineData(400, "Content-Type", "sample/{key}")]
    [InlineData(429, "Retry-After", "{key}")]
    [InlineData(400, "X-Sample", "{key}")]
    public async Task A_header_with_the_key_in_it_is_not_passed_on(int upstreamStatus, string name, string value)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        upstream.Respond = request => new FakeResponse(upstreamStatus, "{}")
        {
            Headers = new Dictionary<string, string> { [name] = value.Replace("{key}", KeyIn(request), StringComparison.Ordinal) },
        };

        var (status, headers, body) = await ForwardWithHeadersAsync(user.Address);

        Assert.False(LeakScan.IsIn(key, Encoding.UTF8.GetBytes(headers)), "The caller received the key in a header");
        Assert.Equal((upstreamStatus, "{}"), (status, Encoding.UTF8.GetString(body)));
    }

    [Theory]
    [InlineData("compressed")]
    [InlineData("compressed without saying so")]
    [InlineData("UTF-16")]
    [InlineData("UTF-16, high byte first")]
    public async Task An_answer_the_broker_cannot_read_is_withheld(string form)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        upstream.Respond = request => new FakeResponse(400, "")
        {
            Headers = form == "compressed" ? new Dictionary<string, string> { ["Content-Encoding"] = "gzip" } : [],
            BinaryBody = Encode(ErrorBody($"You sent {KeyIn(request)}"), form),
        };

        var (status, _, body) = await ForwardWithHeadersAsync(user.Address);
        var answer = await user.AskAsync();

        Assert.False(LeakScan.IsIn(key, body), "The caller received the key in the body");
        Assert.Equal(502, status);
        Assert.Contains(BrokerErrorCodes.UpstreamResponseWithheld, Encoding.UTF8.GetString(body));
        Assert.Equal(ExitCodes.UpstreamFailed, answer.ExitCode);
        Assert.Contains(BrokerErrorCodes.UpstreamResponseWithheld, answer.StandardError);
        user.AssertNothingLeaked(key);
    }

    private static string KeyIn(RecordedRequest request) => request.Headers["Authorization"]["Bearer ".Length..];

    private static byte[] Encode(string text, string form) => form switch
    {
        "UTF-16" => Encoding.Unicode.GetBytes(text),
        "UTF-16, high byte first" => Encoding.BigEndianUnicode.GetBytes(text),
        _ => Compress(text),
    };

    /// <summary>Forwards one request as any program of the user can, and returns the body decompressed if that is possible.</summary>
    private static async Task<(int Status, string Headers, byte[] Body)> ForwardWithHeadersAsync(string address)
    {
        using var http = LocalAddress.CreateClient(address);
        using var request = new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath)
        {
            Headers =
            {
                { BrokerProtocol.VersionHeader, BrokerProtocol.Version },
                { BrokerProtocol.ProfileHeader, BrokerSandbox.Profile },
                { BrokerProtocol.BindingHeader, BrokerSandbox.Endpoint },
                { BrokerProtocol.UpstreamMethodHeader, "POST" },
                { BrokerProtocol.UpstreamPathHeader, BrokerConnection.SystemOnePath },
            },
            Content = new StringContent("{}"),
        };
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        return ((int)response.StatusCode, $"{response.Headers}{response.Content.Headers}", Decompress(body));
    }

    private static byte[] Compress(string text)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return compressed.ToArray();
    }

    private static byte[] Decompress(byte[] body)
    {
        try
        {
            using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
            using var text = new MemoryStream();
            gzip.CopyTo(text);
            return text.ToArray();
        }
        catch (InvalidDataException)
        {
            return body;
        }
    }

    private static string BodyWith(string authorization, string form)
    {
        var key = authorization["Bearer ".Length..];
        return form switch
        {
            "as it is" => ErrorBody($"You sent {authorization}"),
            "escaped" => ErrorBody($"You sent {Escape(key)}"),
            "one character escaped" => ErrorBody($"{key[..20]}{Escape(key[20..21])}{key[21..]}"),
            "as a property name" => $$"""{"{{Escape(key)}}":1}""",
            "escaped, after a byte order mark" => "\ufeff" + ErrorBody(Escape(key)),
            "escaped, next to half a character" => ErrorBody($"\\ud800{Escape(key)}"),
            "escaped, in a JSON text inside JSON" => ErrorBody(Escape(key).Replace("\\", "\\\\", StringComparison.Ordinal)),
            "escaped, in a stream of events" => $"data: {ErrorBody(Escape(key))}\n\ndata: [DONE]\n\n",
            _ => $"<html>{authorization}</html>",
        };
    }

    /// <param name="message">Already in the form it has inside a JSON text.</param>
    private static string ErrorBody(string message) => "{\"error\":{\"message\":\"" + message + "\"}}";

    private static string Escape(string text) => string.Concat(text.Select(c => $"\\u{(int)c:x4}"));
}
