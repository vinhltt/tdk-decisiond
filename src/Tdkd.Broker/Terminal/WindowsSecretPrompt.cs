namespace Tdkd.Broker.Terminal;

/// <summary>The Windows console. Not implemented yet, so every command that needs a terminal refuses to run.</summary>
internal static class WindowsSecretPrompt
{
    public static IUserTerminal Open() => throw new NoTerminalException();
}
