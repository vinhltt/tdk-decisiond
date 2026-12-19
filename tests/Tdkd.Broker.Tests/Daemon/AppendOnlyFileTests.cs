using Tdkd.Broker.Daemon;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Daemon;

public sealed class AppendOnlyFileTests : IDisposable
{
    private const string FolderVariable = "TDKD_TEST_WRITER_FOLDER";
    private const string NameVariable = "TDKD_TEST_WRITER_NAME";
    private const string TargetFile = "target";
    private const string StartFile = "start";
    private const int LinesPerWriter = 2000;

    private readonly TemporaryDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Processes_that_write_at_the_same_time_keep_every_line()
    {
        string[] writers = ["sample-a", "sample-b", "sample-c"];
        var running = writers.Select(writer => ProcessRunner.RunAsync(
            DotnetHost.FileName,
            [
                typeof(AppendOnlyFileTests).Assembly.Location, "-explicit", "only",
                "-method", $"{typeof(AppendOnlyFileTests)}.{nameof(Append_many_lines)}",
            ],
            new ProcessOptions
            {
                Environment = new Dictionary<string, string?> { [FolderVariable] = _directory.Root, [NameVariable] = writer },
            })).ToList();

        // A process needs longer to start than to write its lines, so all of them wait for each other.
        while (!writers.All(writer => File.Exists(_directory.PathOf(writer))) && !running.Any(writer => writer.IsCompleted))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        File.WriteAllText(_directory.PathOf(StartFile), "");
        Assert.All(await Task.WhenAll(running), result => Assert.True(result.ExitCode == 0, result.StandardOutput));

        var expected = writers.SelectMany(writer => Enumerable.Range(0, LinesPerWriter).Select(line => LineOf(writer, line)));
        Assert.Equal(expected.Order(StringComparer.Ordinal), File.ReadAllLines(_directory.PathOf(TargetFile)).Order(StringComparer.Ordinal));
    }

    /// <summary>Not a test of its own: the test above runs it in several processes.</summary>
    [Fact(Explicit = true)]
    public void Append_many_lines()
    {
        var folder = Environment.GetEnvironmentVariable(FolderVariable)!;
        var name = Environment.GetEnvironmentVariable(NameVariable)!;
        using var file = AppendOnlyFile.Open(Path.Combine(folder, TargetFile));
        File.WriteAllText(Path.Combine(folder, name), "");
        while (!File.Exists(Path.Combine(folder, StartFile)))
        {
            Thread.Yield();
        }

        for (var line = 0; line < LinesPerWriter; line++)
        {
            file.Append(System.Text.Encoding.ASCII.GetBytes(LineOf(name, line) + "\n"));
        }
    }

    [Fact]
    public void What_is_in_the_file_stays()
    {
        var path = _directory.PathOf(TargetFile);
        File.WriteAllText(path, "before\n");

        using (var file = AppendOnlyFile.Open(path))
        {
            file.Append("first\n"u8);
            file.Append("second\n"u8);
        }

        Assert.Equal("before\nfirst\nsecond\n", File.ReadAllText(path));
    }

    [Fact]
    public void A_place_that_cannot_be_written_is_an_input_output_failure()
    {
        Assert.Throws<IOException>(() => AppendOnlyFile.Open(_directory.Root));
        Assert.ThrowsAny<IOException>(() => AppendOnlyFile.Open(_directory.PathOf("missing", TargetFile)));
    }

    private static string LineOf(string writer, int line) => $"{writer} {line} {new string('.', line % 60)}";
}
