using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Tests.KeySources;

/// <summary>The environment of this process as the C library sees it.</summary>
[UnsupportedOSPlatform("windows")]
internal static class NativeEnvironment
{
    /// <summary>
    /// Test collection of everything that calls <see cref="SetVariable"/>, so that no test reads this environment while another
    /// one changes it.
    /// </summary>
    public const string Collection = "environment of the C library";

    /// <summary>
    /// Sets a variable where a program that was just started has it. The runtime keeps a copy of its own, and
    /// <see cref="Environment.SetEnvironmentVariable(string, string?)"/> changes only that one.
    /// </summary>
    public static void SetVariable(string name, string value) => Assert.Equal(0, setenv(name, value, 1));

    [DllImport("libc")]
    private static extern int setenv(string name, string value, int overwrite);
}
