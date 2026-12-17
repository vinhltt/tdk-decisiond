using System.Security.Cryptography;
using Tdkd.Broker.Terminal;

namespace Tdkd.TestSupport.Helper;

/// <summary>The program that tests start as a child process.</summary>
internal static class HelperProgram
{
    public const string WithoutTerminal = "without-terminal";
    public const string ReadSecret = "read-secret";

    /// <summary>The assembly of this program next to the running test, to be started with <see cref="DotnetHost"/>.</summary>
    public static string AssemblyFile { get; } = Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll");

    public static int Run(string[] args) => args switch
    {
        [WithoutTerminal, var fileName, .. var arguments] => SessionLauncher.Run(fileName, arguments),
        [ReadSecret] => RunReadSecret(),
        _ => 2,
    };

    /// <summary>Reads a secret with the broker's prompt and prints only its SHA-256, so a test can check what arrived.</summary>
    private static int RunReadSecret()
    {
        try
        {
            using var terminal = UserTerminal.Open();
            Console.WriteLine($"sha256:{Convert.ToHexStringLower(SHA256.HashData(terminal.ReadSecret("Secret: ")))}");
            return 0;
        }
        catch (Exception exception) when (
            exception is NoTerminalException or OperationCanceledException or SecretTooLongException)
        {
            Console.WriteLine(exception.GetType().Name);
            return 1;
        }
    }
}
