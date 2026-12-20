using System.Net;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;

namespace Tdkd.Broker.Tests.Update;

public sealed class GitHubReleasesTests : IDisposable
{
    private const string Releases = "https://github.com/vinhltt/tdk-decisiond/releases";
    private const string File100 = $"{Releases}/download/v1.0.0/SHA256SUMS";
    private const string Storage = "https://release-assets.githubusercontent.com/sample?sig=x";

    private readonly StubHandler _handler = new();
    private readonly GitHubReleases _source;

    public GitHubReleasesTests() => _source = new GitHubReleases(_handler);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _source.Dispose();

    [Fact]
    public async Task The_newest_version_comes_from_the_redirect_to_its_page()
    {
        _handler.Redirects[$"{Releases}/latest"] = $"{Releases}/tag/v1.2.3";

        Assert.Equal(new Version(1, 2, 3), await _source.FindLatestAsync(Token));
        Assert.Equal([$"{Releases}/latest"], _handler.Asked);
    }

    /// <summary>Before the first release, GitHub redirects to the list of releases, which is then empty.</summary>
    [Fact]
    public async Task Without_any_release_it_says_so()
    {
        _handler.Redirects[$"{Releases}/latest"] = Releases;

        var refusal = await Assert.ThrowsAsync<CommandException>(() => _source.FindLatestAsync(Token));
        Assert.Equal(
            (ExitCodes.InvalidUsage, "There is no release yet, so there is nothing to update to. Nothing was changed."),
            BrokerFailure.Describe(refusal));
    }

    [Theory]
    [InlineData($"{Releases}?page=2")]
    [InlineData($"{Releases}/tag/v1.2.3-beta")]
    [InlineData($"{Releases}/tag/v1.2.3/../../x")]
    [InlineData("https://sample.example/vinhltt/tdk-decisiond/releases/tag/v1.2.3")]
    [InlineData("http://github.com/vinhltt/tdk-decisiond/releases/tag/v1.2.3")]
    public async Task Another_answer_names_no_version(string location)
    {
        _handler.Redirects[$"{Releases}/latest"] = location;

        var refusal = await Assert.ThrowsAsync<CommandException>(() => _source.FindLatestAsync(Token));
        Assert.Equal(ExitCodes.InternalError, refusal.ExitCode);
    }

    [Fact]
    public async Task A_file_is_downloaded_through_the_redirect_to_the_storage_of_GitHub()
    {
        _handler.Redirects[File100] = Storage;
        _handler.Contents[Storage] = "sample";

        Assert.Equal("sample"u8.ToArray(), await _source.DownloadAsync(new Version(1, 0, 0), "SHA256SUMS", 6, Token));
        Assert.Equal([File100, Storage], _handler.Asked);
    }

    [Theory]
    [InlineData("https://sample.example/file")]
    [InlineData("https://github.com.sample.example/file")]
    [InlineData("https://raw.githubusercontent.com/file")]
    [InlineData("http://github.com/file")]
    [InlineData("https://github.com:8443/file")]
    [InlineData("https://user@github.com/file")]
    [InlineData("file:///etc/passwd")]
    public async Task A_redirect_to_any_other_place_is_not_followed(string location)
    {
        _handler.Redirects[File100] = location;

        await AssertFailsAsync(ExitCodes.InternalError);
        Assert.Equal([File100], _handler.Asked);
    }

    [Fact]
    public async Task Endless_redirects_end()
    {
        _handler.Redirects[File100] = File100;

        await AssertFailsAsync(ExitCodes.InternalError);
        Assert.InRange(_handler.Asked.Count, 1, 10);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_refused()
    {
        _handler.Contents[File100] = "1234567";

        await AssertFailsAsync(ExitCodes.InternalError);
    }

    [Fact]
    public async Task A_missing_release_is_a_wrong_request() => await AssertFailsAsync(ExitCodes.InvalidUsage);

    [Fact]
    public async Task A_network_failure_is_reported_without_its_details()
    {
        _handler.Failure = new HttpRequestException(HttpRequestError.NameResolutionError, "sample detail");

        var refusal = await AssertFailsAsync(ExitCodes.InternalError);
        Assert.Contains("GitHub cannot be reached", refusal.Message);
        Assert.DoesNotContain("sample detail", refusal.Message);
    }

    [Fact]
    public async Task A_connection_that_breaks_while_the_file_is_read_is_reported_as_nothing_changed()
    {
        _handler.BrokenBody = new IOException("Unable to read data from the transport connection: Connection reset by peer.");

        var refusal = await AssertFailsAsync(ExitCodes.InternalError);

        Assert.Equal("GitHub broke off the download. Nothing was changed.", refusal.Message);
    }

    [Fact]
    public async Task Requests_name_only_the_program()
    {
        _handler.Contents[File100] = "sample";

        await _source.DownloadAsync(new Version(1, 0, 0), "SHA256SUMS", 6, Token);

        Assert.Equal("User-Agent: tdkd-broker", Assert.Single(_handler.Headers).Trim());
    }

    private Task<CommandException> AssertFailsAsync(int exitCode) => AssertFailsAsync(
        () => _source.DownloadAsync(new Version(1, 0, 0), "SHA256SUMS", 6, Token), exitCode);

    private static async Task<CommandException> AssertFailsAsync(Func<Task> action, int exitCode)
    {
        var refusal = await Assert.ThrowsAsync<CommandException>(action);
        Assert.Equal(exitCode, refusal.ExitCode);
        return refusal;
    }

    /// <summary>Answers from the two tables, and 404 for every other address.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        public Dictionary<string, string> Redirects { get; } = [];

        public Dictionary<string, string> Contents { get; } = [];

        public Exception? Failure { get; set; }

        /// <summary>The answer is 200, and reading its body fails with this.</summary>
        public IOException? BrokenBody { get; set; }

        public List<string> Asked { get; } = [];

        public List<string> Headers { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.OriginalString;
            Asked.Add(address);
            Headers.Add(request.Headers.ToString());
            if (Failure is not null)
            {
                throw Failure;
            }

            var response = new HttpResponseMessage(HttpStatusCode.NotFound);
            if (BrokenBody is not null)
            {
                response.StatusCode = HttpStatusCode.OK;
                response.Content = new StreamContent(new BrokenStream(BrokenBody));
            }
            else if (Redirects.TryGetValue(address, out var location))
            {
                response.StatusCode = HttpStatusCode.Found;
                response.Headers.TryAddWithoutValidation("Location", location);
            }
            else if (Contents.TryGetValue(address, out var content))
            {
                response.StatusCode = HttpStatusCode.OK;
                response.Content = new ByteArrayContent(Encoding.ASCII.GetBytes(content));
            }

            return Task.FromResult(response);
        }
    }

    private sealed class BrokenStream(IOException failure) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw failure;

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw failure;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw failure;

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
