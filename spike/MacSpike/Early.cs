using System.Runtime.InteropServices;

namespace MacSpike;

/// <summary>What the constructor in <c>native/early.c</c> did before the runtime started.</summary>
internal static unsafe partial class Early
{
#if EARLY
    [LibraryImport("macspike-early")]
    private static partial byte* early_key();

    [LibraryImport("macspike-early")]
    private static partial int early_stage();

    [LibraryImport("macspike-early")]
    private static partial int early_deny_result();

    [LibraryImport("macspike-early")]
    private static partial int early_core_limit_result();

    [LibraryImport("macspike-early")]
    private static partial int early_threaded();

    [LibraryImport("macspike-early")]
    private static partial int early_variable_count();

    [LibraryImport("macspike-early")]
    private static partial long early_age_microseconds();

    [LibraryImport("macspike-early")]
    private static partial void early_ready();

    [LibraryImport("macspike-early")]
    private static partial void early_keep_heap_copy(byte* bytes, nuint size);

    public static string Describe() =>
        $"stage={early_stage()} deny={early_deny_result()} core_limit={early_core_limit_result()} "
        + $"threaded_before_runtime={early_threaded()} variables_before={early_variable_count()} "
        + $"constructor_after_start_us={early_age_microseconds()}";

    public static byte[]? Key()
    {
        var key = early_key();
        return key is null ? null : Pin(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(key));
    }

    public static void Ready() => early_ready();

    public static void KeepHeapCopy(byte[] bytes)
    {
        fixed (byte* start = bytes)
        {
            early_keep_heap_copy(start, (nuint)bytes.Length);
        }
    }
#else
    public static string Describe() => "no constructor in this build";

    public static byte[]? Key() => null;

    public static void Ready()
    {
    }

    public static void KeepHeapCopy(byte[] bytes)
    {
    }
#endif

    public static byte[] Pin(ReadOnlySpan<byte> bytes)
    {
        var copy = GC.AllocateUninitializedArray<byte>(bytes.Length, pinned: true);
        bytes.CopyTo(copy);
        return copy;
    }
}
