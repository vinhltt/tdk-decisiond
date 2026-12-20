using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>
/// Where the service says why it ended. It has no terminal, and Windows throws away what a service prints. Everybody who is
/// logged on can read these messages, as any other message of the broker they hold no secret.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class ServiceEventLog
{
    /// <summary>Works the same in PowerShell and in the older command prompt.</summary>
    public const string ReadCommand =
        $"wevtutil qe Application \"/q:*[System[Provider[@Name='{InstalledService.Name}']]]\" /c:5 /rd:true /f:text";

    private const string Source = $@"SYSTEM\CurrentControlSet\Services\EventLog\Application\{InstalledService.Name}";

    /// <summary>A part of Windows whose messages consist of nothing but the text that a program gives.</summary>
    private const string MessageFile = @"%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll";

    /// <summary>Tells Windows how to show the messages. Without this they appear with a remark that a description is missing.</summary>
    public static void Register()
    {
        using var key = Registry.LocalMachine.CreateSubKey(Source);
        key.SetValue("EventMessageFile", MessageFile, RegistryValueKind.ExpandString);
        key.SetValue("TypesSupported", 7, RegistryValueKind.DWord); // errors, warnings and information
    }

    public static void Unregister() => Registry.LocalMachine.DeleteSubKey(Source, throwOnMissingSubKey: false);

    public static void WriteError(string message)
    {
        const int longest = 31_000; // Windows takes a little more.
        const ushort error = 1; // EVENTLOG_ERROR_TYPE
        const uint anyMessage = 1;
        var log = RegisterEventSourceW(null, InstalledService.Name);
        if (log == 0)
        {
            return; // The exit code, which the service manager records, is all that is left.
        }

        fixed (char* text = message.Length > longest ? message[..longest] : message)
        {
            var texts = text;
            _ = ReportEventW(log, error, 0, anyMessage, 0, 1, 0, &texts, 0);
        }

        _ = DeregisterEventSource(log);
    }

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint RegisterEventSourceW(string? machine, string source);

    [LibraryImport("advapi32", SetLastError = true)]
    private static partial int ReportEventW(
        nint log, ushort kind, ushort category, uint id, nint user, ushort count, uint dataSize, char** texts, nint data);

    [LibraryImport("advapi32", SetLastError = true)]
    private static partial int DeregisterEventSource(nint log);
}
