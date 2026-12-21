using System.Diagnostics;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

[Collection(ReplacesPrograms.Name)]
public sealed class ProgramFilesTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Both_files_are_replaced_and_the_previous_ones_are_gone()
    {
        ProgramFiles.Replace([Prepare("client", "old", "new"), Prepare("broker", "old", "new")]);

        AssertContents(("broker", "new"), ("client", "new"));
    }

    [Fact]
    public void When_the_second_file_fails_the_first_one_is_restored()
    {
        var second = Prepare("broker", "old", "new");
        File.Delete(second.NewFile);

        var failure = Assert.Throws<CommandException>(() => ProgramFiles.Replace([Prepare("client", "old", "new"), second]));

        Assert.Equal(ExitCodes.InternalError, failure.ExitCode);
        Assert.Contains("are unchanged", failure.Message);
        AssertContents(("broker", "old"), ("client", "old"));
    }

    [Fact]
    public void When_the_second_file_fails_a_first_one_that_did_not_exist_is_removed()
    {
        var first = Prepare("client", null, "new");
        var second = Prepare("broker", "old", "new");
        File.Delete(second.NewFile);

        Assert.Throws<CommandException>(() => ProgramFiles.Replace([first, second]));

        AssertContents(("broker", "old"));
    }

    /// <summary>Windows replaces a program in two steps, and the power can fail between them.</summary>
    [Fact]
    public void A_replacement_that_was_cut_off_is_completed_by_the_next_one()
    {
        var client = Prepare("client", null, "new");
        File.WriteAllText(client.Target + (OperatingSystem.IsWindows() ? ".old-sample" : ".old"), "old");

        ProgramFiles.Replace([client, Prepare("broker", "old", "new")]);

        AssertContents(("broker", "new"), ("client", "new"));
    }

    [Fact]
    public void A_backup_name_that_is_a_second_name_of_another_file_does_not_change_that_file()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows backups have a new name each time");
        var replacement = Prepare("broker", "old", "new");
        var victim = _directory.PathOf("victim");
        File.WriteAllText(victim, "keep");
        using (var link = Process.Start("ln", [victim, replacement.Target + ".old"]))
        {
            link!.WaitForExit();
            Assert.Equal(0, link.ExitCode);
        }


        ProgramFiles.Replace([replacement]);

        Assert.Equal("keep", File.ReadAllText(victim));
        AssertContents(("broker", "new"));
    }

    [Fact]
    public void A_link_in_place_of_the_backup_is_not_written_through_even_when_the_replacement_fails()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows backups have a new name each time");
        var first = Prepare("client", "old", "new");
        var second = Prepare("broker", "old", "new");
        File.Delete(second.NewFile);
        var victim = _directory.PathOf("victim");
        File.WriteAllText(victim, "keep");
        File.CreateSymbolicLink(first.Target + ".old", victim);

        Assert.Throws<CommandException>(() => ProgramFiles.Replace([first, second]));

        Assert.Equal("keep", File.ReadAllText(victim));
        AssertContents(("broker", "old"), ("client", "old"));
    }

    [Fact]
    public void A_folder_in_place_of_a_backup_is_refused_before_any_program_changes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows backups have a new name each time");
        var first = Prepare("client", "old", "new");
        var second = Prepare("broker", "old", "new");
        Directory.CreateDirectory(second.Target + ".old");

        var refusal = Assert.Throws<CommandException>(() => ProgramFiles.Replace([first, second]));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains(second.Target + ".old", refusal.Message);
        Assert.Equal("old", File.ReadAllText(first.Target));
        Assert.Equal("old", File.ReadAllText(second.Target));
        Assert.True(File.Exists(first.NewFile));
    }

    [Fact]
    public async Task A_program_can_be_replaced_again_while_the_first_one_still_runs()
    {
        // A program of the system that runs for a while, copied so that the copy can be replaced.
        var (system, arguments) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "PING.EXE"), new[] { "-n", "30", "127.0.0.1" })
            : ("/bin/sleep", new[] { "30" });
        var target = _directory.PathOf(OperatingSystem.IsWindows() ? "sample.exe" : "sleep");
        File.Copy(system, target);
        using var process = Process.Start(new ProcessStartInfo(target, arguments) { RedirectStandardOutput = true })!;
        try
        {
            foreach (var content in new[] { "new", "newer" })
            {
                var newFile = _directory.PathOf("new");
                await File.WriteAllTextAsync(newFile, content, TestContext.Current.CancellationToken);

                ProgramFiles.Replace([new Replacement(newFile, target)]);

                Assert.False(process.HasExited, "The copied program does not run, so this proves nothing");
                Assert.Equal(content, await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            process.Kill();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        // Windows kept the file of the running program, and lets go of it a moment after the program ended.
        var waiting = Stopwatch.StartNew();
        while (Directory.GetFiles(_directory.Root).Length > 1 && waiting.Elapsed < TimeSpan.FromSeconds(30))
        {
            ProgramFiles.DeletePrevious([target]);
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Equal([target], Directory.EnumerateFiles(_directory.Root));
    }

    [Fact]
    public async Task A_program_that_cannot_start_has_no_version()
    {
        var file = _directory.PathOf("sample");
        await File.WriteAllTextAsync(file, "no program", TestContext.Current.CancellationToken);

        Assert.Null(await ProgramFiles.ReadVersionAsync(file, TestContext.Current.CancellationToken));
        Assert.Null(await ProgramFiles.ReadVersionAsync(_directory.PathOf("missing"), TestContext.Current.CancellationToken));
    }

    private Replacement Prepare(string name, string? current, string next)
    {
        Directory.CreateDirectory(_directory.PathOf("new"));
        Directory.CreateDirectory(_directory.PathOf("bin"));
        var replacement = new Replacement(_directory.PathOf("new", name), _directory.PathOf("bin", name));
        File.WriteAllText(replacement.NewFile, next);
        if (current is not null)
        {
            File.WriteAllText(replacement.Target, current);
        }

        return replacement;
    }

    private void AssertContents(params (string Name, string Content)[] expected) => Assert.Equal(
        expected,
        Directory.EnumerateFiles(_directory.PathOf("bin")).Order(StringComparer.Ordinal)
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file))));
}
