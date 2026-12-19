using System.Runtime.Versioning;
using Tdkd.TestSupport.Helper;

namespace Tdkd.TestSupport.Pty;

/// <summary>
/// Runs a program that cannot open <c>/dev/tty</c>, as under an agent or a service. Redirecting standard input is not enough
/// for that, because the program would still reach the terminal of the person who runs the tests.
/// </summary>
public static class NoControllingTerminal
{
    public static Task<ProcessResult> RunAsync(
        string fileName, IEnumerable<string> arguments, ProcessOptions? options = null) =>
        RunAsync(HelperProgram.WithoutTerminal, fileName, arguments, options);

    /// <summary>
    /// Windows has two ways to be without a terminal. <see cref="RunAsync(string, IEnumerable{string}, ProcessOptions?)"/> gives
    /// the program a console without a window, which can be opened although nobody can type there. This one gives it none.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static Task<ProcessResult> RunWithoutConsoleAsync(
        string fileName, IEnumerable<string> arguments, ProcessOptions? options = null) =>
        RunAsync(HelperProgram.WithoutConsole, fileName, arguments, options);

    private static Task<ProcessResult> RunAsync(
        string way, string fileName, IEnumerable<string> arguments, ProcessOptions? options) =>
        ProcessRunner.RunAsync(DotnetHost.FileName, [HelperProgram.AssemblyFile, way, fileName, .. arguments], options);
}
