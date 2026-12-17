using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace Tdkd.TestSupport.Windows;

/// <summary>
/// A certificate authority that the current user trusts and the computer does not. Windows asks the user about it in a window,
/// and any program of the user can answer there, which is what this class does.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class UserTrustedRoot : IDisposable
{
    private readonly string _thumbprint;

    public UserTrustedRoot(X509Certificate2 authority)
    {
        _thumbprint = authority.Thumbprint;
        using var answer = new Timer(_ => AnswerOwnWindows(), null, dueTime: 200, period: 200);
        var adding = Task.Run(() =>
        {
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            store.Add(authority);
        });
        if (!adding.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("Windows still waits for the answer of the user");
        }
    }

    /// <summary>Deletes the entry directly, because the usual way asks again.</summary>
    public void Dispose() => Registry.CurrentUser.DeleteSubKey(
        $@"Software\Microsoft\SystemCertificates\Root\Certificates\{_thumbprint}", throwOnMissingSubKey: false);

    private static unsafe void AnswerOwnWindows() => _ = EnumWindows(&AnswerYes, 0);

    [UnmanagedCallersOnly]
    private static int AnswerYes(nint window, nint parameter)
    {
        const uint command = 0x111; // WM_COMMAND
        const int yes = 6; // IDYES
        _ = GetWindowThreadProcessId(window, out var owner);
        if (owner == Environment.ProcessId && IsWindowVisible(window) != 0)
        {
            _ = PostMessageW(window, command, yes, 0);
        }

        return 1;
    }

    [LibraryImport("user32")]
    private static unsafe partial int EnumWindows(delegate* unmanaged<nint, nint, int> visit, nint parameter);

    [LibraryImport("user32")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint process);

    [LibraryImport("user32")]
    private static partial int IsWindowVisible(nint window);

    [LibraryImport("user32")]
    private static partial int PostMessageW(nint window, uint message, nint parameter, nint more);
}
