namespace Tdkd.TestSupport.Pty;

/// <summary>Not implemented yet; needs a ConPTY.</summary>
internal sealed class WindowsPty : IPty
{
    public bool IsSupported => false;

    public Task<PtyResult> RunAsync(PtyCommand command) =>
        throw new PlatformNotSupportedException("The terminal harness is not implemented for Windows yet");
}
