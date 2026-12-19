using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Broker.Hardening;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>Which account this process acts as, and which account a file belongs to.</summary>
[SupportedOSPlatform("linux")]
internal static partial class LinuxIdentity
{
    public const uint Root = 0;

    public static uint RealUserId => getuid();

    /// <summary>
    /// Makes every thread of this process use the rights of another account for files, until the result is disposed. The
    /// process stays root underneath, so it can go back, and the other account can neither signal nor trace it.
    /// </summary>
    /// <exception cref="Win32Exception">The process is not root.</exception>
    public static IDisposable ActAs(LinuxAccount account)
    {
        // The group goes first, because only root may change it.
        Check(setegid(account.GroupId));
        try
        {
            Check(seteuid(account.UserId));
            return new Return();
        }
        catch
        {
            _ = setegid(Root);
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

    /// <summary>The kernel lets other processes look into this one again whenever it changes its account.</summary>
    private static void KeepProtected()
    {
        if (!LinuxProcess.Protect())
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

    [LibraryImport("libc", SetLastError = true)]
    private static partial int seteuid(uint userId);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setegid(uint groupId);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lchown(string path, uint userId, uint groupId);

    private sealed class Return : IDisposable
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
            KeepProtected();
        }
    }
}
