namespace Tdkd.TestSupport.Pty;

/// <summary>A terminal from the <c>script</c> program of util-linux.</summary>
internal sealed class UtilLinuxScriptPty : IPty
{
    public bool IsSupported => true;

    // Without "--echo always", script turns echo off because its own input is a pipe, and a program that forgot to hide a
    // secret would pass its test.
    public Task<PtyResult> RunAsync(PtyCommand command) => ScriptRunner.RunAsync(
        command,
        shellCommand => ["--quiet", "--return", "--flush", "--echo", "always", "--command", shellCommand, "/dev/null"]);
}
