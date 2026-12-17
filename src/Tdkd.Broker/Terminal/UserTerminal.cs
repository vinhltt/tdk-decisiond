namespace Tdkd.Broker.Terminal;

/// <summary>Opens the terminal of the user who started this process.</summary>
internal static class UserTerminal
{
    /// <exception cref="NoTerminalException">
    /// The process has no controlling terminal. No option or variable skips this check.
    /// </exception>
    public static IUserTerminal Open() =>
        OperatingSystem.IsWindows() ? WindowsSecretPrompt.Open() : UnixTerminal.Open();
}
