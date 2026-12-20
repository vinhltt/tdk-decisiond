using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Tests.Upstream;

public class UpstreamOriginTests
{
    [Theory]
    [InlineData("https://gateway.sample.example", "https://gateway.sample.example", false)]
    [InlineData("https://gateway.sample.example/", "https://gateway.sample.example", false)]
    [InlineData("https://Gateway.Sample.Example:8443", "https://gateway.sample.example:8443", false)]
    [InlineData("https://localhost:4000", "https://localhost:4000", true)]
    [InlineData("http://localhost:11434", "http://localhost:11434", true)]
    [InlineData("http://127.0.0.1:11434", "http://127.0.0.1:11434", true)]
    [InlineData("http://[::1]:11434", "http://[::1]:11434", true)]
    public void Accepts_https_and_loopback_http(string text, string normalized, bool isLoopback)
    {
        Assert.True(UpstreamOrigin.TryParse(text, out var origin, out _));
        Assert.Equal(normalized, origin.ToString());
        Assert.Equal(isLoopback, origin.IsLoopback);
    }

    [Theory]
    [InlineData("http://localhost:8080", "http://127.0.0.1:8080 or http://[::1]:8080")]
    [InlineData("http://LocalHost", "http://127.0.0.1 or http://[::1]")]
    public void A_key_may_not_go_over_http_to_a_name(string text, string spelling)
    {
        Assert.EndsWith(spelling, UpstreamOrigin.Parse(text).KeyProblem);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://127.1:8080")]
    [InlineData("http://[::1]:8080")]
    [InlineData("http://[0:0:0:0:0:0:0:1]:8080")]
    [InlineData("https://localhost:8443")]
    [InlineData("https://gateway.sample.example")]
    public void A_key_may_go_over_tls_and_to_a_numeric_loopback_address(string text)
    {
        Assert.Null(UpstreamOrigin.Parse(text).KeyProblem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("gateway.sample.example")]
    [InlineData("http://gateway.sample.example")]
    [InlineData("http://localhost.sample.example")]
    [InlineData("http://127.0.0.1.sample.example")]
    [InlineData("http://10.0.0.1")]
    [InlineData("ftp://gateway.sample.example")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://user@gateway.sample.example")]
    [InlineData("https://gateway.sample.example/v1")]
    [InlineData("https://gateway.sample.example?x=1")]
    [InlineData("https://gateway.sample.example#x")]
    public void Refuses_everything_else_with_a_reason(string text)
    {
        Assert.False(UpstreamOrigin.TryParse(text, out var origin, out var problem));
        Assert.Null(origin);
        Assert.NotEmpty(problem);
        Assert.Throws<FormatException>(() => UpstreamOrigin.Parse(text));
    }
}
