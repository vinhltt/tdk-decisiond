using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.KeySources.Helper;

/// <summary>
/// The C library calls that check and run a helper program on Linux. Numbers and layouts are the same on x64 and arm64, and
/// in glibc, which the tests run on, and musl, which the released program contains.
/// </summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class HelperLibC
{
    public const int Interrupted = 4; // EINTR
    public const int TryAgain = 11; // EAGAIN

    public const int NoControllingTerminal = 0x100; // O_NOCTTY
    public const int NonBlocking = 0x800; // O_NONBLOCK
    public const int CloseOnExec = 0x80000; // O_CLOEXEC
    public const int ReadWrite = 2; // O_RDWR; reading only is zero

    public const int SetDescriptorFlags = 2; // F_SETFD
    public const int CloseDescriptorOnExec = 1; // FD_CLOEXEC
    public const int SetOwnerSignal = 10; // F_SETSIG
    public const int SetLease = 1024; // F_SETLEASE
    public const int GetLease = 1025; // F_GETLEASE
    public const int ReadLease = 0; // F_RDLCK

    public const int MayWrite = 2; // W_OK

    public const int UrgentDataSignal = 23; // SIGURG
    public const int KillSignal = 9; // SIGKILL

    public const short InputReady = 1; // POLLIN
    public const int NoWait = 1; // WNOHANG

    /// <summary>Larger than posix_spawnattr_t (336 bytes) and posix_spawn_file_actions_t (80 bytes).</summary>
    public const int SpawnStateSize = 512;

    public const int SignalSetSize = 128; // sigset_t
    public const short SpawnDefaultSignals = 0x04; // POSIX_SPAWN_SETSIGDEF
    public const short SpawnSignalMask = 0x08; // POSIX_SPAWN_SETSIGMASK
    public const short SpawnNewSession = 0x80; // POSIX_SPAWN_SETSID

    private const int EmptyPath = 0x1000; // AT_EMPTY_PATH
    private const uint TypeAndOwner = 0x1 | 0x8; // STATX_TYPE | STATX_UID
    private const int TypeMask = 0xF000; // S_IFMT
    private const int RegularFile = 0x8000; // S_IFREG

    public static string LastError => Marshal.GetLastPInvokeErrorMessage();

    /// <summary>Returns whether the open file is a regular one, and the user it belongs to; null when the kernel does not say.</summary>
    public static (bool IsRegular, uint Owner)? Describe(SafeFileHandle file) =>
        statx(file, "", EmptyPath, TypeAndOwner, out var status) == 0 && (status.Filled & TypeAndOwner) == TypeAndOwner
            ? ((status.Mode & TypeMask) == RegularFile, status.Owner)
            : null;

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int close(int descriptor);

    // fcntl is variadic in C. Its argument is an integer, which both architectures pass in the same register as a fixed one.
    [LibraryImport("libc", SetLastError = true)]
    public static partial int fcntl(SafeFileHandle file, int command, int argument);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int fcntl(int descriptor, int command, int argument);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int access(string path, int mode);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int pipe2(int* ends, int flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int poll(ref PollDescriptor descriptor, nuint count, int timeoutMilliseconds);

    [LibraryImport("libc", SetLastError = true)]
    public static partial nint read(int descriptor, ref byte buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int kill(int process, int signal);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int waitpid(int process, out int status, int options);

    [LibraryImport("libc")]
    public static partial int sigfillset(void* set);

    [LibraryImport("libc")]
    public static partial int sigemptyset(void* set);

    // The posix_spawn family returns the error instead of setting errno.
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int posix_spawn(
        out int process, string path, void* fileActions, void* attributes, byte** arguments, byte** environment);

    [LibraryImport("libc")]
    public static partial int posix_spawn_file_actions_init(void* fileActions);

    [LibraryImport("libc")]
    public static partial int posix_spawn_file_actions_destroy(void* fileActions);

    [LibraryImport("libc")]
    public static partial int posix_spawn_file_actions_adddup2(void* fileActions, int from, int to);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int posix_spawn_file_actions_addopen(void* fileActions, int to, string path, int flags, uint mode);

    [LibraryImport("libc")]
    public static partial int posix_spawnattr_init(void* attributes);

    [LibraryImport("libc")]
    public static partial int posix_spawnattr_destroy(void* attributes);

    [LibraryImport("libc")]
    public static partial int posix_spawnattr_setflags(void* attributes, short flags);

    [LibraryImport("libc")]
    public static partial int posix_spawnattr_setsigdefault(void* attributes, void* set);

    [LibraryImport("libc")]
    public static partial int posix_spawnattr_setsigmask(void* attributes, void* set);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statx(SafeFileHandle directory, string path, int flags, uint wanted, out FileStatus status);

    [StructLayout(LayoutKind.Sequential)]
    public struct PollDescriptor
    {
        public int Descriptor;
        public short Wanted;
        public short Happened;
    }

    /// <summary>struct statx, which has one layout on every architecture, unlike struct stat.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileStatus
    {
        [FieldOffset(0)]
        public uint Filled;

        [FieldOffset(20)]
        public uint Owner;

        [FieldOffset(28)]
        public ushort Mode;
    }
}
