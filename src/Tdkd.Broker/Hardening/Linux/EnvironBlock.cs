using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Vault;

namespace Tdkd.Broker.Hardening.Linux;

/// <summary>
/// Reads environment variables as bytes. <see cref="Environment.GetEnvironmentVariable(string)"/> is no option for a key:
/// it returns a text object, which nobody can overwrite.
/// </summary>
/// <remarks>
/// In the static program, the variables named with <c>--key-env</c> are no longer in the environment. The constructor in
/// <c>Native/early-hardening.c</c> took their values out and overwrote them there before the runtime started, and it hands
/// them out here until <see cref="DiscardKeyVariables"/> is called. A development build has no constructor: it reads such a variable where it
/// is and leaves it there, so it is no place for a real key.
/// </remarks>
[SupportedOSPlatform("linux")]
internal static unsafe partial class EnvironBlock
{
    /// <summary>
    /// Returns the value in a new pinned buffer that the caller zeroes, or null when the variable is not set.
    /// </summary>
    public static byte[]? Read(string name)
    {
        var value = Find(name);
        return value is null ? null : SecretBytes.Copy(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(value));
    }

    /// <summary>True when the variable is set, even if it is empty.</summary>
    public static bool IsSet(string name) => Find(name) is not null;

    /// <summary>Overwrites the values of all variables named with <c>--key-env</c>. From then on they are not set.</summary>
    public static void DiscardKeyVariables()
    {
#if TDKD_NATIVE_HARDENING
        tdkd_discard_key_variables();
#endif
    }

#if TDKD_NATIVE_HARDENING
    private static byte* Find(string name)
    {
        var keyValue = tdkd_key_variable(name);
        return keyValue is not null ? keyValue : getenv(name);
    }

    [LibraryImport("tdkd-early", StringMarshalling = StringMarshalling.Utf8)]
    private static partial byte* tdkd_key_variable(string name);

    [LibraryImport("tdkd-early")]
    private static partial void tdkd_discard_key_variables();
#else
    private static byte* Find(string name) => getenv(name);
#endif

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial byte* getenv(string name);
}
