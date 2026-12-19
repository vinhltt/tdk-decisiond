using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>Builds and signs programs with the tools of Xcode.</summary>
internal static class MacPrograms
{
    public static async Task CompileAsync(string source, string output, params string[] options)
    {
        var file = $"{output}.c";
        await File.WriteAllTextAsync(file, source, TestContext.Current.CancellationToken);
        await RunAsync(Requirements.Program("cc"), ["-o", output, file, .. options]);
    }

    /// <summary>Signs a program without a certificate. With no options, that is the signature every program gets.</summary>
    public static Task SignAsync(string program, params string[] options) =>
        RunAsync("/usr/bin/codesign", ["--force", "--sign", "-", .. options, program]);

    private static async Task RunAsync(string tool, string[] arguments)
    {
        var result = await ProcessRunner.RunAsync(tool, arguments);
        Assert.True(result.ExitCode == 0, $"{Path.GetFileName(tool)} failed: {result.StandardError}");
    }
}
