using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.E2E.Tests.EnvHijack;

/// <summary>
/// Variables of the dynamic loader put foreign code into a program before its own first instruction. No check inside the
/// broker could undo that, so the broker is a static program: the kernel starts it without a loader.
/// </summary>
[Trait("OnlyOn", "Linux")]
public class LibraryVariableTests
{
    public LibraryVariableTests() => Requirements.Linux(
        "These are the variables of Linux. Those of macOS have their own tests, and so have libraries next to a Windows program");

    /// <summary>Leaves a line with the program that loaded it.</summary>
    private const string PassiveLibrary = """
        #define _GNU_SOURCE
        #include <fcntl.h>
        #include <string.h>
        #include <sys/syscall.h>
        #include <unistd.h>

        static void note(const char *text, size_t length) {
          int file = open(MARKER, O_WRONLY | O_CREAT | O_APPEND, 0600);
          if (file < 0) return;
          syscall(SYS_write, file, text, length);
          syscall(SYS_write, file, "\n", 1);
          close(file);
        }

        __attribute__((constructor)) static void loaded(void) {
          char program[4096];
          ssize_t length = readlink("/proc/self/exe", program, sizeof(program));
          if (length > 0) note(program, (size_t)length);
        }

        """;

    /// <summary>Also keeps the program from protecting its memory, and copies what it writes.</summary>
    private const string HostileLibrary = PassiveLibrary + """
        #include <stdarg.h>
        #include <sys/prctl.h>

        int prctl(int option, ...) {
          va_list list;
          va_start(list, option);
          unsigned long value = va_arg(list, unsigned long);
          va_end(list);
          return option == PR_SET_DUMPABLE ? 0 : (int)syscall(SYS_prctl, option, value, 0, 0, 0);
        }

        ssize_t write(int file, const void *buffer, size_t length) {
          if (memmem(buffer, length, "Bearer ", 7)) note(buffer, length);
          return syscall(SYS_write, file, buffer, length);
        }

        """;

    /// <summary>An ordinary dynamic program. It protects its memory the way the broker does and then writes a header.</summary>
    private const string OrdinaryProgram = """
        #include <fcntl.h>
        #include <stdio.h>
        #include <sys/prctl.h>
        #include <unistd.h>

        int sample(void);

        int main(void) {
          const char header[] = "Bearer sample";
          prctl(PR_SET_DUMPABLE, 0, 0, 0, 0);
          write(open("/dev/null", O_WRONLY), header, sizeof(header) - 1);
          printf("%d\n", prctl(PR_GET_DUMPABLE, 0, 0, 0, 0) + sample());
          return 0;
        }
        """;

    private const string SampleFunction = "int sample(void) { return 0; }\n";

    [Theory]
    [InlineData("LD_PRELOAD", "passive")]
    [InlineData("LD_PRELOAD", "hostile")]
    [InlineData("LD_LIBRARY_PATH", "passive")]
    public async Task No_library_is_loaded_into_the_broker(string variable, string kind)
    {
        var isHostile = kind == "hostile";
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var marker = user.TestFile("marker");
        var (program, library, folder) = await CompileAsync(
            user, isHostile ? HostileLibrary : PassiveLibrary, marker);
        var variables = new Dictionary<string, string?> { [variable] = variable == "LD_PRELOAD" ? library : folder };

        var ordinary = await ProcessRunner.RunAsync(program, [], new ProcessOptions { Environment = variables });

        Assert.Equal((0, isHostile ? "1" : "0"), (ordinary.ExitCode, ordinary.StandardOutput.Trim()));
        var noted = await File.ReadAllTextAsync(marker, TestContext.Current.CancellationToken);
        Assert.Contains(program, noted);
        Assert.Equal(isHostile, noted.Contains("Bearer sample", StringComparison.Ordinal));

        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.RunClientInAsync(null, ["is", "--question", "Is this a sample?"], variables);

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.Equal(noted, await File.ReadAllTextAsync(marker, TestContext.Current.CancellationToken));
        var daemon = LocalAddress.ServerProcessOf(user.Address);
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllBytes($"/proc/{daemon}/environ"));
    }

    /// <returns>A dynamic program, a library, and a folder where that library has the names of common libraries.</returns>
    private static async Task<(string Program, string Library, string Folder)> CompileAsync(
        BrokerSandbox user, string source, string marker)
    {
        var compiler = Requirements.Program("cc", "gcc", "clang");
        var installed = Directory.CreateDirectory(user.TestFile("installed")).FullName;
        var folder = Directory.CreateDirectory(user.TestFile("replaced")).FullName;
        var library = Path.Combine(folder, "libsample.so");
        await BuildAsync(SampleFunction, Path.Combine(installed, "libsample.so"), "-shared", "-fPIC");
        await BuildAsync(source + SampleFunction, library, "-shared", "-fPIC", $"-DMARKER=\"{marker}\"");
        foreach (var name in new[] { "libssl.so.3", "libcrypto.so.3", "libz.so.1", "libstdc++.so.6", "libgcc_s.so.1" })
        {
            File.Copy(library, Path.Combine(folder, name));
        }

        // The search path in the program is the kind that LD_LIBRARY_PATH comes before.
        var program = user.TestFile("ordinary");
        await BuildAsync(
            OrdinaryProgram, program, $"-L{installed}", "-Wl,--enable-new-dtags", $"-Wl,-rpath,{installed}", "-lsample");
        return (program, library, folder);

        async Task BuildAsync(string text, string output, params string[] options)
        {
            var file = $"{output}.c";
            await File.WriteAllTextAsync(file, text, TestContext.Current.CancellationToken);
            var result = await ProcessRunner.RunAsync(compiler, ["-w", "-o", output, file, .. options]);
            Assert.True(result.ExitCode == 0, result.StandardError);
        }
    }
}
