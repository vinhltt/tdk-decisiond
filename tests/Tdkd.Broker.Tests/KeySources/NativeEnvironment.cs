using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Tests.KeySources;

/// <summary>The environment of this process as the C library sees it.</summary>
[UnsupportedOSPlatform("windows")]
internal static class NativeEnvironment
{
    /// <summary>Name of <see cref="NativeEnvironmentCollection"/>.</summary>
    public const string Collection = "environment of the C library";

    /// <summary>
    /// Sets a variable where a program that was just started has it. The runtime keeps a copy of its own, and
    /// <see cref="Environment.SetEnvironmentVariable(string, string?)"/> changes only that one.
    /// </summary>
    public static void SetVariable(string name, string value) => Assert.Equal(0, setenv(name, value, 1));

    [DllImport("libc")]
    private static extern int setenv(string name, string value, int overwrite);
}

/// <summary>
/// Tests that change or check what a program gets from this whole process: its variables and its open files. No other test may
/// run at that time. It could read a variable while it is changed, and the certificates that OpenSSL has open for it are passed
/// on to a program that starts at that moment.
/// </summary>
[CollectionDefinition(NativeEnvironment.Collection, DisableParallelization = true)]
public sealed class NativeEnvironmentCollection;
