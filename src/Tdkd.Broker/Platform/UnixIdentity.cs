using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Broker.Hardening;

namespace Tdkd.Broker.Platform;

/// <summary>Which account this process acts as, and which account a file belongs to.</summary>
[UnsupportedOSPlatform("windows")]
internal static partial class UnixIdentity
{
    public const uint Root = 0;

    public static uint RealUserId => getuid();

    public static uint EffectiveUserId => geteuid();

    /// <summary>
    /// Makes every thread of this process use the rights of another account for files, until the result is disposed. The
    /// process stays root underneath, so it can go back, and the other account can neither signal nor trace it.
    /// </summary>
    /// <exception cref="Win32Exception">The process is not root.</exception>
    public static IDisposable ActAs(UnixAccount account)
    {
        var groups = SupplementaryGroups();
        var own = account.GroupId;
        try
        {
            // The groups of the administrator go as well, because they open files that are closed to the other account. They go
            // first, because only root may change them. An empty list would mean the group of root on macOS.
            Check(setgroups(1, ref own));
            Check(setegid(account.GroupId));
            Check(seteuid(account.UserId));
            return new Return(groups);
        }
        catch
        {
            _ = seteuid(Root);
            _ = setegid(Root);
            _ = SetGroups(groups);
            throw;
        }
        finally
        {
            KeepProtected();
        }
    }

    /// <summary>Gives a file or folder to an account. A link itself changes hands, not what it leads to.</summary>
    /// <exception cref="IOException">The owner cannot be changed.</exception>
    public static void GiveTo(string path, uint userId, uint groupId)
    {
        if (lchown(path, userId, groupId) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"{path} cannot be given to another account: {Marshal.GetPInvokeErrorMessage(error)}");
        }
    }

    private static uint[] SupplementaryGroups()
    {
        // With size 0 the call only returns the number of groups and leaves the list alone.
        uint unused = 0;
        var count = getgroups(0, ref unused);
        Check(Math.Min(count, 0));
        if (count == 0)
        {
            return [];
        }

        var groups = new uint[count];
        count = getgroups(count, ref groups[0]);
        Check(Math.Min(count, 0));
        return groups[..count];
    }

    private static int SetGroups(uint[] groups)
    {
        uint unused = Root;
        return setgroups((nuint)groups.Length, ref groups.Length == 0 ? ref unused : ref groups[0]);
    }

    /// <summary>The kernel of Linux lets other processes look into this one again whenever it changes its account.</summary>
    private static void KeepProtected()
    {
        if (OperatingSystem.IsLinux() && !LinuxProcess.Protect())
        {
            throw new UnsafeEnvironmentException("The process could not be protected again after it changed its account");
        }
    }

    private static void Check(int result)
    {
        if (result != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("libc")]
    private static partial uint getuid();

    [LibraryImport("libc")]
    private static partial uint geteuid();

    [LibraryImport("libc", SetLastError = true)]
    private static partial int seteuid(uint userId);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setegid(uint groupId);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getgroups(int size, ref uint list);

    // The size is an int on macOS and a size_t on Linux. Both pass it in a whole register.
    [LibraryImport("libc", SetLastError = true)]
    private static partial int setgroups(nuint size, ref uint list);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lchown(string path, uint userId, uint groupId);

    private sealed class Return(uint[] groups) : IDisposable
    {
        private bool _isDone;

        public void Dispose()
        {
            if (_isDone)
            {
                return;
            }

            _isDone = true;
            Check(seteuid(Root));
            Check(setegid(Root));
            Check(SetGroups(groups));
            KeepProtected();
        }
    }
}
