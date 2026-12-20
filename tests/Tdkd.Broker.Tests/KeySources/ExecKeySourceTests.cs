using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.KeySources.Helper;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Tests.KeySources;

[SupportedOSPlatform("linux")]
[Collection(NativeEnvironment.Collection)]
public sealed class ExecKeySourceTests : IDisposable
{
    private const string PrintFile = "read -r key <\"$0\"; printf '%s\\n' \"$key\"";

    private const int BrokenPipeSignal = 13; // SIGPIPE

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly TemporaryDirectory _directory;

    public ExecKeySourceTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux takes keys from helpers");
        _directory = new TemporaryDirectory();
    }

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void What_the_recorded_program_prints_is_the_key()
    {
        var sentinel = SentinelKey.Create();

        Assert.Equal(sentinel.Bytes, Resolve(LinuxProgram.ShellHelper(PrintFile, sentinel.WriteTo(_directory))));
    }

    [Theory]
    [InlineData("printf 'sample-key'", "sample-key")]
    [InlineData("printf 'sample-key\\n'", "sample-key")]
    [InlineData("printf 'sample-key\\n\\n'", "sample-key\n")]
    [InlineData("printf 'sample-key\\r\\n'", "sample-key\r")]
    public void Exactly_one_line_end_is_removed(string script, string expected)
    {
        // What is left is refused later, because a key cannot contain it.
        Assert.Equal(expected, Encoding.ASCII.GetString(Resolve(LinuxProgram.ShellHelper(script))));
    }

    [Fact]
    public void Output_may_be_as_long_as_the_longest_key_and_no_longer()
    {
        var longest = _directory.PathOf("longest");
        var tooLong = _directory.PathOf("too-long");
        File.WriteAllText(longest, new string('k', 4096) + "\n");
        File.WriteAllText(tooLong, new string('k', 4097));

        Assert.Equal(4096, Resolve(LinuxProgram.ShellHelper(PrintFile, longest)).Length);
        Assert.Contains("printed more than", Refusal(LinuxProgram.ShellHelper(PrintFile, tooLong)));
    }

    [Fact]
    public async Task A_helper_that_prints_without_end_is_stopped_and_not_quoted()
    {
        var sentinel = SentinelKey.Create();
        var pidFile = _directory.PathOf("pid");

        var message = Refusal(LinuxProgram.ShellHelper(
            $"echo $$ >'{pidFile}'; read -r key <\"$0\"; while :; do echo \"$key\"; done", sentinel.WriteTo(_directory)));

        Assert.Contains("printed more than", message);
        Assert.False(sentinel.IsIn(message));
        Assert.True(await LinuxProgram.HasEndedAsync(int.Parse(File.ReadAllText(pidFile))), "The helper is still running");
    }

    [Fact]
    public void A_program_with_other_content_is_never_started()
    {
        var program = LinuxProgram.CopyOf(LinuxProgram.Shell, _directory);
        var marker = _directory.PathOf("marker");
        var helper = LinuxProgram.Helper(program, ["-c", $"echo ran >'{marker}'; echo sample-key"]);
        Assert.Equal("sample-key"u8.ToArray(), Resolve(helper));
        File.Delete(marker);

        LinuxProgram.Append(program, "x");

        Assert.Contains("its content is different", Refusal(helper));
        Assert.False(File.Exists(marker), "The changed program was started");
    }

    [Fact]
    public void A_file_that_takes_the_place_of_the_checked_program_is_not_started()
    {
        var path = LinuxProgram.CopyOf(LinuxProgram.Shell, _directory);
        var impostor = _directory.PathOf("impostor");
        File.Copy("/bin/true", impostor);
        using var program = VerifiedProgram.Open(path, LinuxProgram.HashOf(path));

        File.Move(impostor, path, overwrite: true);

        Assert.Equal("checked"u8.ToArray(), Run(program, "-c", "echo checked"));
    }

    [Fact]
    public void A_program_that_someone_wants_to_overwrite_after_the_check_is_not_started()
    {
        var path = LinuxProgram.CopyOf(LinuxProgram.Shell, _directory);
        using var program = VerifiedProgram.Open(path, LinuxProgram.HashOf(path));

        Assert.False(LinuxProgram.TryOpenForWriting(path), "The program could be overwritten after the check");

        var exception = Assert.Throws<HelperException>(() => Run(program, "-c", "echo checked"));
        Assert.Contains("is being changed", exception.Message);
    }

    [Fact]
    public async Task A_writer_waits_until_the_helper_is_done()
    {
        var path = LinuxProgram.CopyOf(LinuxProgram.Shell, _directory);
        Task writer;
        using (VerifiedProgram.Open(path, LinuxProgram.HashOf(path)))
        {
            writer = Task.Run(() => File.AppendAllText(path, "x"), TestContext.Current.CancellationToken);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.False(writer.IsCompleted, "The program was overwritten while the broker relied on it");
        }

        await writer.WaitAsync(Patience, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void A_program_that_is_open_for_writing_is_refused()
    {
        var path = LinuxProgram.CopyOf(LinuxProgram.Shell, _directory);
        var helper = LinuxProgram.Helper(path, ["-c", "echo sample-key"]);
        using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        Assert.Contains("is open for writing", Refusal(helper));
    }

    [Fact]
    public void A_script_is_refused_although_its_content_is_the_recorded_one()
    {
        var script = _directory.PathOf("sample-helper");
        LinuxProgram.Write(script, "#!/bin/sh\necho sample-key\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Assert.Contains("is a script", Refusal(LinuxProgram.Helper(script, [])));
        Assert.Equal("sample-key"u8.ToArray(), Resolve(LinuxProgram.Helper(LinuxProgram.Shell, [script])));
    }

    [Fact]
    public void Only_a_regular_file_with_an_absolute_path_is_a_program()
    {
        var pipe = _directory.PathOf("pipe");
        LinuxProgram.CreateNamedPipe(pipe);
        var text = _directory.PathOf("text");
        LinuxProgram.Write(text, "sample");
        var link = _directory.PathOf("sh");
        File.CreateSymbolicLink(link, LinuxProgram.Shell);

        Assert.Contains("is not a regular file", Refusal(At(_directory.Root)));
        Assert.Contains("is not a regular file", Refusal(At(pipe)));
        Assert.Contains("cannot be opened", Refusal(At(_directory.PathOf("missing"))));
        Assert.Contains("no absolute path", Refusal(At("bin/sh")));
        Assert.Contains("could not be started", Refusal(LinuxProgram.Helper(text, [])));
        Assert.Equal("sample-key"u8.ToArray(), Resolve(LinuxProgram.Helper(link, ["-c", "echo sample-key"])));

        static HelperKey At(string path) =>
            new() { FileName = path, Sha256 = new string('0', 64), Arguments = [], PassedVariables = [] };
    }

    [Fact]
    public void The_helper_gets_the_declared_variables_and_nothing_else()
    {
        NativeEnvironment.SetVariable("SAMPLE_EXEC_TOKEN", "sample token=1");
        NativeEnvironment.SetVariable("SAMPLE_EXEC_KEY", "sample-other");
        var options = new KeySourceOptions(["SAMPLE_EXEC_KEY", "SAMPLE_EXEC_TOKEN"]);

        var none = Refusal(LinuxProgram.Helper("/usr/bin/env", []), options);
        var declared = Resolve(LinuxProgram.Helper("/usr/bin/env", [], "SAMPLE_EXEC_TOKEN", "HOME"), options);

        Assert.Contains("printed nothing", none);
        Assert.Equal(
            $"SAMPLE_EXEC_TOKEN=sample token=1\nHOME={Environment.GetEnvironmentVariable("HOME")}",
            Encoding.UTF8.GetString(declared));
    }

    [Fact]
    public void A_declared_variable_that_is_not_available_is_refused_by_its_name()
    {
        NativeEnvironment.SetVariable("SAMPLE_EXEC_UNNAMED", "sample");

        var unnamed = Refusal(LinuxProgram.Helper("/usr/bin/env", [], "SAMPLE_EXEC_UNNAMED"));
        var path = Refusal(LinuxProgram.Helper("/usr/bin/env", [], "PATH"));
        var missing = Refusal(
            LinuxProgram.Helper("/usr/bin/env", [], "SAMPLE_EXEC_MISSING"), new KeySourceOptions(["SAMPLE_EXEC_MISSING"]));

        Assert.Contains("SAMPLE_EXEC_UNNAMED, which no --key-env option names", unnamed);
        Assert.Contains("PATH, which no --key-env option names", path);
        Assert.Contains("SAMPLE_EXEC_MISSING, which is not set", missing);
    }

    [Fact]
    public void A_key_that_was_stored_as_the_name_of_a_variable_is_not_repeated()
    {
        var key = "sample" + Guid.NewGuid().ToString("N");

        var refusal = Refusal(LinuxProgram.Helper("/usr/bin/env", [], key));

        Assert.DoesNotContain(key, refusal);
        Assert.Contains("replace it at its provider", refusal);
        Assert.DoesNotContain("Set the variable", refusal);
    }

    [Fact]
    public void Arguments_arrive_as_they_are_because_no_shell_reads_them()
    {
        string[] arguments = ["$HOME", "a b", "*", "; echo sample", "", "ä"];

        var key = Resolve(LinuxProgram.ShellHelper("printf '[%s]' \"$@\"", ["sample", .. arguments]));

        Assert.Equal("[$HOME][a b][*][; echo sample][][ä]", Encoding.UTF8.GetString(key));
        Assert.Contains("argument", Refusal(LinuxProgram.ShellHelper("echo sample-key", "a\0b")));
    }

    [Fact]
    public void The_helper_inherits_no_descriptor_and_has_no_input_no_terminal_and_the_usual_signals()
    {
        using var file = File.OpenRead("/dev/null");
        var inherited = LinuxProgram.CreateInheritedDescriptor(file);
        try
        {
            // The loop itself opens the directory, so an entry counts only when it is still there afterwards.
            var descriptors = Resolve(LinuxProgram.ShellHelper(
                "for entry in /proc/$$/fd/*; do [ -e \"$entry\" ] && printf '%s ' \"${entry##*/}\"; done; "
                + "read -r line; printf '%s' \"[$line]\"; (: </dev/tty) 2>/dev/null || printf none; printf ' %s' $$"));
            var session = Resolve(LinuxProgram.ShellHelper("read -r line </proc/$$/stat; echo \"$$ $line\""));
            var ignored = Resolve(LinuxProgram.ShellHelper(
                "while read -r name value; do [ \"$name\" = SigIgn: ] && echo \"$value\"; done </proc/$$/status; :"));

            Assert.StartsWith("0 1 2 []none ", Encoding.ASCII.GetString(descriptors));
            var fields = Encoding.ASCII.GetString(session).Split(' ');
            Assert.Equal((fields[0], fields[0]), (fields[5], fields[6])); // process group and session

            // The runtime ignores broken pipes, and a helper that did too would go on after its output was closed. A shell
            // may ignore other signals on its own.
            Assert.Equal(0, Convert.ToInt64(Encoding.ASCII.GetString(ignored), 16) & (1L << (BrokenPipeSignal - 1)));
        }
        finally
        {
            LinuxProgram.CloseDescriptor(inherited);
        }
    }

    /// <summary>
    /// The broker marks what is open right before it starts a helper. What another thread opens after that has to keep itself out.
    /// </summary>
    [Fact]
    public void A_vault_that_is_saved_at_the_same_time_leaves_nothing_open_in_the_helper()
    {
        using var stop = new CancellationTokenSource();
        var saver = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                PrivateFile.Replace(_directory.PathOf("sample"), "sample"u8);
            }
        });
        saver.Start();
        try
        {
            for (var start = 0; start < 100; start++)
            {
                var descriptors = Resolve(LinuxProgram.ShellHelper(
                    "for entry in /proc/$$/fd/*; do [ -e \"$entry\" ] && printf '%s ' \"${entry##*/}\"; done; :"));

                Assert.Equal("0 1 2 ", Encoding.ASCII.GetString(descriptors));
            }
        }
        finally
        {
            stop.Cancel();
            saver.Join();
        }
    }

    [Fact]
    public void A_helper_that_fails_is_refused_and_what_it_printed_is_not_shown()
    {
        var sentinel = SentinelKey.Create();
        var script = "read -r key <\"$0\"; echo \"$key\"; echo \"$key\" >&2; ";
        var file = sentinel.WriteTo(_directory);

        var failed = Refusal(LinuxProgram.ShellHelper(script + "exit 3", file));
        var killed = Refusal(LinuxProgram.ShellHelper(script + "kill -9 $$", file));
        var silent = Refusal(LinuxProgram.ShellHelper("read -r key <\"$0\"; echo \"$key\" >&2", file));

        Assert.Contains("failed with exit code 3", failed);
        Assert.Contains("was ended by signal 9", killed);
        Assert.Contains("printed nothing", silent);
        Assert.False(sentinel.IsIn(failed + killed + silent));
    }

    [Fact]
    public void The_error_messages_of_the_helper_go_nowhere()
    {
        var link = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "command -v readlink"]) { RedirectStandardOutput = true })!
            .StandardOutput.ReadToEnd().Trim();

        var target = Resolve(LinuxProgram.ShellHelper($"'{link}' /proc/$$/fd/2"));

        Assert.Equal("/dev/null", Encoding.ASCII.GetString(target));
    }

    [Theory]
    [InlineData("wait")] // hangs itself
    [InlineData("exit 0")] // leaves a child behind that keeps the output open
    [InlineData("echo sample-key; exec >&-; wait")] // prints a key and hangs afterwards
    public async Task A_helper_that_does_not_finish_is_stopped_with_its_children(string end)
    {
        var pidFile = _directory.PathOf("pid");
        var redirect = end.Contains("exec", StringComparison.Ordinal) ? ">/dev/null" : "";
        var watch = Stopwatch.StartNew();

        var message = Refusal(
            LinuxProgram.ShellHelper($"/bin/sleep 300 {redirect} & echo $$ $! >'{pidFile}'; {end}"),
            timeout: TimeSpan.FromSeconds(1));

        Assert.Contains("did not finish within 1 seconds", message);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), Patience);
        foreach (var process in File.ReadAllText(pidFile).Split(' '))
        {
            Assert.True(await LinuxProgram.HasEndedAsync(int.Parse(process)), $"Process {process} is still running");
        }
    }

    [Fact]
    public void A_binding_with_another_source_is_refused()
    {
        var binding = new VaultBinding { Name = "openrouter", Key = new EnvironmentKey("SAMPLE_KEY") };

        Assert.Throws<KeySourceException>(() => new ExecKeySource(new KeySourceOptions([])).Resolve(binding));
    }

    private static byte[] Resolve(HelperKey helper, KeySourceOptions? options = null, TimeSpan? timeout = null) =>
        new ExecKeySource(options ?? new KeySourceOptions([]), timeout ?? Patience)
            .Resolve(new VaultBinding { Name = "openrouter", Key = helper });

    private static string Refusal(HelperKey helper, KeySourceOptions? options = null, TimeSpan? timeout = null)
    {
        var exception = Assert.Throws<KeySourceException>(() => Resolve(helper, options, timeout));
        Assert.StartsWith("The helper program of openrouter ", exception.Message);
        return exception.Message;
    }

    private static byte[] Run(VerifiedProgram program, params string[] arguments)
    {
        using var environment = new NativeTextArray([]);
        using var texts = new NativeTextArray([.. arguments.Prepend("sh").Select(Encoding.UTF8.GetBytes)]);
        return HelperProcess.ReadKey(program, texts, environment, Patience);
    }
}
