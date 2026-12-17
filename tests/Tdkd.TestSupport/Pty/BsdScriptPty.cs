namespace Tdkd.TestSupport.Pty;

/// <summary>A terminal from the BSD <c>script</c> program that macOS ships.</summary>
internal sealed class BsdScriptPty : IPty
{
    public bool IsSupported => true;

    public Task<PtyResult> RunAsync(PtyCommand command) => ScriptRunner.RunAsync(
        command,
        shellCommand => ["-q", "/dev/null", "/bin/sh", "-c", shellCommand]);
}
