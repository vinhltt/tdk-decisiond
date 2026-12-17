using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Tdkd.Broker.Terminal;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>The process that <see cref="WindowsLauncher"/> started: how it knows that, and how it leaves the terminal.</summary>
[SupportedOSPlatform("windows")]
internal static class LaunchedProcess
{
    /// <summary>
    /// Holds the handle through which the launcher is told that it may end. Setting it by hand gains nothing: a process that
    /// finds it only asks itself whether it is protected, and refuses to run when it is not.
    /// </summary>
    public const string ReadyVariable = "TDKD_LAUNCHER_HANDLE";

    private static SafeFileHandle? s_ready;
    private static ReleasableWriter? s_output;
    private static ReleasableWriter? s_error;

    /// <summary>Returns false when somebody else started this process.</summary>
    public static bool TryJoin()
    {
        if (Environment.GetEnvironmentVariable(ReadyVariable) is not { } text)
        {
            return false;
        }

        const uint pipe = 3; // FILE_TYPE_PIPE
        const uint inherit = 1;
        Environment.SetEnvironmentVariable(ReadyVariable, null);
        if (nint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var handle)
            && SystemCalls.GetFileType(handle) == pipe)
        {
            // Programs that this process starts must not keep the launcher waiting.
            SystemCalls.Require(SystemCalls.SetHandleInformation(handle, inherit, 0));
            s_ready = new SafeFileHandle(handle, ownsHandle: true);
        }

        Console.SetOut(s_output = new ReleasableWriter(ConsoleWriter.For(StandardStream.Output.Handle) ?? Console.Out));
        Console.SetError(s_error = new ReleasableWriter(ConsoleWriter.For(StandardStream.Error.Handle) ?? Console.Error));
        return true;
    }

    /// <summary>
    /// Gives up the streams, the folder and the console of the shell, and only then tells the launcher. In that order, because
    /// the end of the launcher may close the console, and that must not end this process.
    /// </summary>
    public static void LeaveTerminal()
    {
        if (s_ready is null)
        {
            return;
        }

        s_output?.Release();
        s_error?.Release();
        StandardStream.CloseAll();

        // A folder cannot be deleted while a process works in it.
        Directory.SetCurrentDirectory(Environment.SystemDirectory);
        _ = SystemCalls.FreeConsole();

        using (var signal = new FileStream(s_ready, FileAccess.Write, bufferSize: 0))
        {
            signal.WriteByte(1);
        }

        s_ready = null;
    }
}
