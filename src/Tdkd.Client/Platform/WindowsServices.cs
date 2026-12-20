using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace Tdkd.Client.Platform;

/// <summary>The services of Windows as far as every user can read about them.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsServices
{
    /// <summary>False as well when Windows does not say.</summary>
    public static bool IsInstalled(string name)
    {
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            return service is not null;
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
