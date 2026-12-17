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
        ProcessRunner.RunAsync(
            DotnetHost.FileName,
            [HelperProgram.AssemblyFile, HelperProgram.WithoutTerminal, fileName, .. arguments],
            options);
}
