namespace Tdkd.TestSupport.Pty;

/// <summary>Runs programs that need a terminal, on any system the tests run on.</summary>
public static class PtyHarness
{
    private static readonly IPty Pty =
        OperatingSystem.IsWindows() ? new WindowsPty()
        : OperatingSystem.IsMacOS() ? new BsdScriptPty()
        : new UtilLinuxScriptPty();

    /// <summary>False where the harness is not implemented yet; tests that need it skip themselves.</summary>
    public static bool IsSupported => Pty.IsSupported;

    /// <exception cref="TimeoutException">An awaited text never appeared, or the program did not end.</exception>
    public static Task<PtyResult> RunAsync(PtyCommand command) => Pty.RunAsync(command);
}

internal interface IPty
{
    bool IsSupported { get; }

    Task<PtyResult> RunAsync(PtyCommand command);
}
