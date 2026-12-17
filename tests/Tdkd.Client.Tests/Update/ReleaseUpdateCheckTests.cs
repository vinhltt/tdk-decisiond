using System.Diagnostics;
using System.Net;
using System.Text;
using Tdkd.Client.Update;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Update;

public sealed class ReleaseUpdateCheckTests : IDisposable
{
    private const string Releases = "https://github.com/vinhltt/tdk-decisiond/releases";

    private readonly TemporaryDirectory _directory = new();
    private readonly StubHandler _gitHub = new() { Location = $"{Releases}/tag/v1.2.0" };
    private readonly FixedClock _clock = new();

    private string State => _directory.PathOf("state", "tdkd");

    private string CacheFile => Path.Combine(State, ReleaseUpdateCheck.CacheFileName);

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("1.1.9", "1.2.0")]
    [InlineData("1.2.0", null)]
    [InlineData("1.10.0", null)]
    public async Task A_newer_release_is_found_by_its_number(string current, string? expected) =>
        Assert.Equal(expected, await FindAsync(current));

    [Fact]
    public async Task GitHub_is_asked_once_a_day_and_the_answer_is_remembered()
    {
        Assert.Equal("1.2.0", await FindAsync());
        _clock.Now += TimeSpan.FromHours(23);
        Assert.Equal("1.2.0", await FindAsync());
        Assert.Equal(1, _gitHub.Requests);

        _gitHub.Location = $"{Releases}/tag/v1.3.0";
        _clock.Now += TimeSpan.FromHours(2);
        Assert.Equal("1.3.0", await FindAsync());
        Assert.Equal("1.3.0", await FindAsync());
        Assert.Equal(2, _gitHub.Requests);
    }

    [Fact]
    public async Task The_request_says_nothing_about_the_user_or_the_version()
    {
        await FindAsync();

        Assert.Equal($"HEAD {Releases}/latest User-Agent: tdkd", _gitHub.LastRequest);
    }

    [Fact]
    public async Task Without_a_network_it_stays_silent_and_does_not_try_again_on_the_same_day()
    {
        _gitHub.Failure = new HttpRequestException("sample");

        Assert.Null(await FindAsync());
        Assert.Null(await FindAsync());
        Assert.Equal(1, _gitHub.Requests);
    }

    [Fact]
    public async Task A_known_release_is_still_reported_when_the_next_question_fails()
    {
        await FindAsync();
        _gitHub.Failure = new HttpRequestException("sample");
        _clock.Now += TimeSpan.FromDays(2);

        Assert.Equal("1.2.0", await FindAsync());
        Assert.Equal("1.2.0", await FindAsync());
        Assert.Equal(2, _gitHub.Requests);
    }

    [Fact]
    public async Task An_answer_that_never_comes_costs_only_the_timeout()
    {
        _gitHub.IgnoresCancellation = true;
        var watch = Stopwatch.StartNew();

        Assert.Null(await FindAsync(timeout: TimeSpan.FromMilliseconds(200)));
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(5));
        Assert.Null(await FindAsync());
        Assert.Equal(1, _gitHub.Requests);
    }

    [Theory]
    [InlineData("v9.9.9\u001b[31mrun this")]
    [InlineData("v9.9.9 ")]
    [InlineData("v9.9.9\n")]
    [InlineData("9.9.9")]
    [InlineData("v9.9")]
    [InlineData("v9.9.9-beta")]
    [InlineData("v99999999999.0.0")]
    [InlineData("\0\0\0")]
    public async Task Other_text_in_the_cache_is_never_returned(string content)
    {
        Directory.CreateDirectory(State);
        await File.WriteAllTextAsync(CacheFile, content, TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(CacheFile, _clock.Now.UtcDateTime);

        Assert.Null(await FindAsync());
        _clock.Now += TimeSpan.FromDays(1);
        Assert.Equal("1.2.0", await FindAsync());
    }

    [Fact]
    public async Task A_huge_cache_file_is_not_read_to_its_end()
    {
        Directory.CreateDirectory(State);
        await File.WriteAllTextAsync(CacheFile, "v9.9.9" + new string('0', 1_000_000), TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(CacheFile, _clock.Now.UtcDateTime);

        Assert.Null(await FindAsync());
    }

    [Fact]
    public async Task A_cache_from_the_future_is_out_of_date()
    {
        await FindAsync();
        File.SetLastWriteTimeUtc(CacheFile, _clock.Now.UtcDateTime.AddYears(1));

        await FindAsync();
        Assert.Equal(2, _gitHub.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Releases)]
    [InlineData($"{Releases}/tag/v1.3.0\u001b[31m")]
    [InlineData($"{Releases}/tag/v1.3.0-beta")]
    [InlineData("https://sample.example/vinhltt/tdk-decisiond/releases/tag/v1.3.0")]
    public async Task Another_answer_of_GitHub_is_unknown(string? location)
    {
        _gitHub.Location = location;

        Assert.Null(await FindAsync());
    }

    [Fact]
    public async Task When_the_attempt_cannot_be_recorded_GitHub_is_not_asked()
    {
        // A file where the folder should be.
        await File.WriteAllTextAsync(_directory.PathOf("state"), "", TestContext.Current.CancellationToken);

        Assert.Null(await FindAsync());
        Assert.Equal(0, _gitHub.Requests);
    }

    [Fact]
    public async Task A_development_build_neither_asks_nor_writes()
    {
        Assert.Null(await FindAsync("0.0.0-dev"));
        Assert.Equal(0, _gitHub.Requests);
        Assert.False(Directory.Exists(State));
    }

    [Fact]
    public async Task Only_the_user_can_read_the_cache()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes only");
        await FindAsync();

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(CacheFile));
        }

        Assert.Equal("v1.2.0", await File.ReadAllTextAsync(CacheFile, TestContext.Current.CancellationToken));
    }

    private Task<string?> FindAsync(string current = "1.0.0", TimeSpan? timeout = null) =>
        new ReleaseUpdateCheck(State, () => _gitHub, _clock, timeout ?? TimeSpan.FromSeconds(30))
            .FindNewerVersionAsync(current, TestContext.Current.CancellationToken);

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public string? Location { get; set; }

        public Exception? Failure { get; set; }

        public bool IgnoresCancellation { get; set; }

        public int Requests { get; private set; }

        public string LastRequest { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastRequest = $"{request.Method} {request.RequestUri} {request.Headers.ToString().Trim()}";
            if (IgnoresCancellation)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            var response = new HttpResponseMessage(HttpStatusCode.Found) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("x")) };
            response.Headers.TryAddWithoutValidation("Location", Location);
            return response;
        }

        // The check disposes its client after every question, and this one handler answers all of them.
        protected override void Dispose(bool disposing)
        {
        }
    }
}
