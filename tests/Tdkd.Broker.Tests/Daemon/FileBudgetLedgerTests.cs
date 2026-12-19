using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

public sealed class FileBudgetLedgerTests : IDisposable
{
    private static readonly BudgetKey Key = new("sample-dev", "openrouter");
    private static readonly BudgetLimit TwoRequests = new(2, null);

    private readonly TemporaryDirectory _directory = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 17, 23, 59, 0, TimeSpan.Zero));

    private string BudgetFile => _directory.PathOf(FileBudgetLedger.FileName);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void What_was_used_is_still_used_after_a_restart()
    {
        var before = Open();
        Assert.True(before.TryCountRequest(Key, TwoRequests));
        before.AddInputTokens(Key, 40);
        Assert.True(before.TryCountRequest(Key, TwoRequests));

        var after = Open();

        Assert.Equal((2, 40), (after.GetUsage(Key).Requests, after.GetUsage(Key).InputTokens));
        Assert.False(after.TryCountRequest(Key, TwoRequests));
        Assert.True(after.TryCountRequest(new BudgetKey("sample-dev", "openai"), TwoRequests));
    }

    [Fact]
    public void A_request_is_on_the_disk_before_it_is_granted()
    {
        var ledger = Open();

        ledger.TryCountRequest(Key, TwoRequests);

        Assert.Contains("\"requests\":1", File.ReadAllText(BudgetFile));
    }

    [Fact]
    public void A_new_day_starts_at_zero_also_when_the_file_is_from_yesterday()
    {
        var ledger = Open();
        ledger.TryCountRequest(Key, TwoRequests);
        ledger.TryCountRequest(Key, TwoRequests);

        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(0, Open().GetUsage(Key).Requests);
        Assert.True(ledger.TryCountRequest(Key, TwoRequests));
        Assert.Equal(1, Open().GetUsage(Key).Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"schema_version":1}""")]
    [InlineData("""{"schema_version":2,"usage":[]}""")]
    [InlineData("""{"schema_version":1,"usage":null}""")]
    [InlineData("""{"schema_version":1,"usage":[null]}""")]
    [InlineData("""{"schema_version":1,"usage":[],"sample":1}""")]
    [InlineData("""{"schema_version":1,"usage":[{"profile":"sample-dev","binding":"openrouter","day":"2026-12-17","requests":-1,"input_tokens":0}]}""")]
    [InlineData("""{"schema_version":1,"usage":[{"profile":null,"binding":"openrouter","day":"2026-12-17","requests":1,"input_tokens":0}]}""")]
    [InlineData("""{"schema_version":1,"usage":[{"profile":"sample-dev","binding":"openrouter","requests":1,"input_tokens":0}]}""")]
    public void A_damaged_file_is_refused_and_left_as_it_is(string content)
    {
        File.WriteAllText(BudgetFile, content);

        var refused = Assert.Throws<BudgetLedgerException>(Open);

        Assert.Contains(BudgetFile, refused.Message);
        Assert.Equal(content, File.ReadAllText(BudgetFile));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_folder_that_cannot_be_written_stops_the_start()
    {
        RequireFileModes();
        File.SetUnixFileMode(_directory.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Contains("cannot be written", Assert.Throws<BudgetLedgerException>(Open).Message);
        }
        finally
        {
            MakeWritable();
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void While_nothing_can_be_stored_no_request_is_granted_and_no_count_is_lost()
    {
        RequireFileModes();
        var ledger = Open();
        Assert.True(ledger.TryCountRequest(Key, new BudgetLimit(10, null)));
        File.SetUnixFileMode(_directory.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            ledger.AddInputTokens(Key, 40);
            Assert.Throws<BudgetLedgerException>(() => ledger.TryCountRequest(Key, new BudgetLimit(10, null)));
        }
        finally
        {
            MakeWritable();
        }

        Assert.False(ledger.TryCountRequest(Key, new BudgetLimit(null, 40)));
        Assert.True(ledger.TryCountRequest(Key, new BudgetLimit(10, null)));

        // The refused request counts as well: too many is the safe side.
        Assert.Equal((3, 40), (Open().GetUsage(Key).Requests, Open().GetUsage(Key).InputTokens));
    }

    private FileBudgetLedger Open() => FileBudgetLedger.Open(_directory.Root, _clock);

    [UnsupportedOSPlatform("windows")]
    private void MakeWritable() => File.SetUnixFileMode(
        _directory.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    private static void RequireFileModes() => Assert.SkipWhen(
        OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "File modes do not stop this user");
}
