using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Tdkd.TestSupport.Memory;

/// <summary>The Linux calls of the memory probes. Each throws <see cref="Win32Exception"/> when the kernel refuses it.</summary>
internal static unsafe partial class LinuxCalls
{
    private const int SetChildSubreaper = 36; // PR_SET_CHILD_SUBREAPER
    private const int CoreResource = 4; // RLIMIT_CORE
    private const int WaitForAnyThread = 0x40000000; // __WALL

    private const nint PeekData = 2;
    private const nint Attach = 16;
    private const nint Detach = 17;

    /// <summary>Makes this process the parent of every descendant whose own parent ends.</summary>
    public static void AdoptOrphans() => Require(prctl(SetChildSubreaper, 1, 0, 0, 0));

    public static void RaiseCoreLimit()
    {
        Limit limit;
        Require(getrlimit(CoreResource, &limit));
        limit.Soft = limit.Hard;
        Require(setrlimit(CoreResource, &limit));
    }

    public static byte[] ReadMemory(int process, long address, int length)
    {
        var buffer = new byte[length];
        fixed (byte* target = buffer)
        {
            var local = new Segment { Start = (nint)target, Length = (nuint)length };
            var remote = new Segment { Start = (nint)address, Length = (nuint)length };
            var count = process_vm_readv(process, &local, 1, &remote, 1, 0);
            Require(count);
            return buffer[..(int)count];
        }
    }

    /// <summary>Stops one thread of the process as a debugger does, reads one word, and lets it go on.</summary>
    public static byte[] TraceAndReadWord(int process, long address)
    {
        Require(ptrace(Attach, process, 0, 0));
        try
        {
            int status;
            Require(waitpid(process, &status, WaitForAnyThread));

            // The C library returns the word itself, so a failure shows only in the error number.
            Marshal.SetLastSystemError(0);
            var word = ptrace(PeekData, process, (nint)address, 0);
            return Marshal.GetLastPInvokeError() == 0 ? BitConverter.GetBytes((long)word) : throw new Win32Exception();
        }
        finally
        {
            _ = ptrace(Detach, process, 0, 0);
        }
    }

    /// <summary>Replaces this process by another program, which keeps its process id and its children.</summary>
    public static void Execute(string fileName, params string[] arguments)
    {
        Console.Out.Flush();
        string?[] all = [fileName, .. arguments, null];
        _ = execv(fileName, all);
        throw new Win32Exception();
    }

    private static void Require(nint result)
    {
        if (result < 0)
        {
            throw new Win32Exception();
        }
    }

    private struct Limit
    {
        public nuint Soft;
        public nuint Hard;
    }

    private struct Segment
    {
        public nint Start;
        public nuint Length;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int prctl(int option, nuint first, nuint second, nuint third, nuint fourth);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getrlimit(int resource, Limit* limit);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setrlimit(int resource, Limit* limit);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint process_vm_readv(
        int process, Segment* local, nuint localCount, Segment* remote, nuint remoteCount, nuint flags);

    // Variadic in C. On Linux x64 and arm64, variable arguments are passed like fixed ones.
    [LibraryImport("libc", SetLastError = true)]
    private static partial nint ptrace(nint request, int process, nint address, nint data);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int waitpid(int process, int* status, int options);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int execv(string fileName, string?[] arguments);
}
