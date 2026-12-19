using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd;

/// <summary>Compiled into both programs; see <c>WindowsLibraries.targets</c> for the part that the linker has in it.</summary>
internal static partial class WindowsLibraries
{
    /// <summary>
    /// From here on, Windows looks for libraries only in its own folder. This has to be the first thing a program does: two of
    /// the libraries that it is linked to need others in turn, and the linker put off loading them until their first use.
    /// </summary>
    /// <exception cref="Win32Exception">Windows refused. It never does in a supported version.</exception>
    [SupportedOSPlatform("windows")]
    public static void LoadOnlyFromSystemFolder()
    {
        const uint systemFolder = 0x800; // LOAD_LIBRARY_SEARCH_SYSTEM32
        if (SetDefaultDllDirectories(systemFolder) == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int SetDefaultDllDirectories(uint flags);
}
