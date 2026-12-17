namespace Tdkd.Broker.Hardening;

/// <summary>Protects the process before any command runs.</summary>
internal static class ProcessHardening
{
    /// <summary>
    /// First call in <c>Main</c>, before arguments are parsed and before any secret can exist. It does nothing yet; no
    /// command reads a secret yet either.
    /// </summary>
    /// <exception cref="UnsafeEnvironmentException">The environment could redirect traffic or load foreign code.</exception>
    public static void ApplyAtStartup()
    {
    }
}
