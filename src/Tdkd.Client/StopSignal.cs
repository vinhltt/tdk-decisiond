using System.Runtime.InteropServices;

namespace Tdkd.Client;

/// <summary>Gives a program that was stopped from outside an exit code that says so.</summary>
internal static class StopSignal
{
    /// <summary>
    /// Ends the program as soon as the signal arrives. Nothing in it needs a clean-up, and waiting for one would let a read of
    /// standard input that never ends hold it back.
    /// </summary>
    /// <returns>Ends the handling when disposed.</returns>
    public static IDisposable Handle(PosixSignal signal, int exitCode, TextWriter error) =>
        PosixSignalRegistration.Create(signal, _ =>
        {
            error.WriteLine(
                $"tdkd: stopped by {signal}. A request that was already sent may still count towards the budget and cost money");
            Environment.Exit(exitCode);
        });
}
