using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>
/// A variable of the loader puts foreign code into a program before its own first instruction. No check inside the program
/// could undo that. The signature of the released programs keeps the loader from doing it.
/// </summary>
public sealed class InsertedLibraryTests : IDisposable
{
    /// <summary>Leaves a line with the program that loaded it.</summary>
    private const string Library = """
        #include <fcntl.h>
        #include <mach-o/dyld.h>
        #include <stdio.h>
        #include <unistd.h>

        __attribute__((constructor)) static void loaded(void) {
          char program[4096] = "?";
          unsigned size = sizeof program;
          _NSGetExecutablePath(program, &size);
          int file = open(MARKER, O_WRONLY | O_CREAT | O_APPEND, 0600);
          dprintf(file, "%s\n", program);
          close(file);
        }
        """;

    private readonly TemporaryDirectory _directory = new();

    public InsertedLibraryTests() => MacRequirements.System();

    private string Marker => _directory.PathOf("marker");

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("tdkd")]
    [InlineData("tdkd-broker")]
    public async Task No_library_is_inserted_into_a_released_program(string program)
    {
        var released = program == "tdkd" ? PublishedBinaries.Client : PublishedBinaries.Broker;
        var variables = await InsertLibraryAsync();

        // The same program with the signature that every program gets, so that only the signature makes the difference.
        var ordinary = await CopyWithOrdinarySignatureAsync(released);
        await RunAsync(ordinary);
        Assert.Equal(ordinary, (await File.ReadAllTextAsync(Marker, TestContext.Current.CancellationToken)).Trim());
        File.Delete(Marker);

        var result = await RunAsync(released);

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.StandardError));
        Assert.False(File.Exists(Marker), "The library was loaded");

        Task<ProcessResult> RunAsync(string file) =>
            ProcessRunner.RunAsync(file, ["--version"], new ProcessOptions { Environment = variables });
    }

    [Fact]
    public async Task Unlock_and_the_daemon_run_without_the_library()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var variables = await InsertLibraryAsync();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);

        // On the way through the terminal and the shell, the variable reaches the program. This one only says that it refuses.
        var ordinary = await CopyWithOrdinarySignatureAsync(PublishedBinaries.Broker);
        await using var other = new BrokerSandbox(ordinary);
        Assert.Equal(ExitCodes.UnsafeEnvironment, (await other.RunBrokerAsync(["unlock"], [], variables)).ExitCode);
        Assert.Contains(ordinary, await File.ReadAllTextAsync(Marker, TestContext.Current.CancellationToken));
        File.Delete(Marker);

        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.RunClientInAsync(null, ["is", "--question", "Is this a sample?"], variables);

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.False(File.Exists(Marker), "The library was loaded");
    }

    /// <summary>Whoever signs the program again takes its protection away, for example to look into it.</summary>
    [Fact]
    public async Task A_broker_with_another_signature_refuses_to_run()
    {
        var broker = await CopyWithOrdinarySignatureAsync(PublishedBinaries.Broker);

        var result = await ProcessRunner.RunAsync(broker, ["key", "list"]);

        Assert.Equal((ExitCodes.UnsafeEnvironment, ""), (result.ExitCode, result.StandardOutput));
        Assert.Contains("Use the released program", result.StandardError);
    }

    private async Task<IReadOnlyDictionary<string, string?>> InsertLibraryAsync()
    {
        var library = _directory.PathOf("libsample.dylib");
        await MacPrograms.CompileAsync(Library, library, "-dynamiclib", $"-DMARKER=\"{Marker}\"");
        return new Dictionary<string, string?> { ["DYLD_INSERT_LIBRARIES"] = library };
    }

    private async Task<string> CopyWithOrdinarySignatureAsync(string program)
    {
        var copy = _directory.PathOf(Path.GetFileName(program));
        File.Copy(program, copy);
        await MacPrograms.SignAsync(copy);
        return copy;
    }
}
