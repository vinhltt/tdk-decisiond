using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>
/// The process that the user starts. It never sees a secret: it starts the same command again in a process that is protected
/// from its first moment, and waits until that process ends or lets go of the terminal.
/// </summary>
/// <remarks>
/// A process that restricts itself is too late. Other programs of the user can open it in the meantime, and what they opened
/// stays open. They can still go for this process, which holds a handle of the new one for a moment, so this is an obstacle
/// and no boundary.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsLauncher
{
    private const uint Suspended = 0x4;
    private const uint WithoutConsole = 0x8; // DETACHED_PROCESS
    private const uint UnicodeEnvironment = 0x400;
    private const uint ExtendedStartupInfo = 0x80000;
    private const uint UseStandardHandles = 0x100;

    private const nint HandleList = 0x00020002; // PROC_THREAD_ATTRIBUTE_HANDLE_LIST
    private const nint MitigationPolicy = 0x00020007; // PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY

    // Look for every library in the system folder first, load none from a network share, and take part in no extension point
    // such as a window hook.
    private const ulong Mitigations = (1ul << 60) | (1ul << 52) | (1ul << 32);

    private const uint WaitAndEnd = 0x101001; // SYNCHRONIZE, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_TERMINATE

#if SECURITY_CONTROL
    // The negative control of the security tests starts its process the same way, and leaves out only the protection.
    private static bool IsProtected => false;
#else
    private static bool IsProtected => true;
#endif

    /// <param name="startsPrograms">
    /// Leaves out the list for new threads. Programs that the process starts would inherit it, and could not use the pipes
    /// that connect them.
    /// </param>
    /// <returns>The exit code of the protected process, or success once it runs in the background.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The protected process could not be started.</exception>
    public static int Run(bool startsPrograms)
    {
        // The protected process gets these as well and decides what they mean.
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);
        using var quit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, context => context.Cancel = true);

        if (IsProtected)
        {
            AccessList.Apply(SystemCalls.GetCurrentProcess(), AccessList.ForProcess);
            AccessList.Apply(SystemCalls.GetCurrentThread(), AccessList.ForThread);
        }

        SystemCalls.Require(SystemCalls.CreatePipe(out var ready, out var readyOfChild, null, 0));
        using (ready)
        {
            using var process = Start(readyOfChild, startsPrograms);
            if (WaitForSignal(ready))
            {
                return ExitCodes.Success;
            }

            _ = SystemCalls.WaitForSingleObject(process, SystemCalls.Infinite);
            SystemCalls.Require(SystemCalls.GetExitCodeProcess(process, out var exitCode));
            return (int)exitCode;
        }
    }

    /// <summary>Returns a handle that can only wait for the process and end it.</summary>
    private static SafeProcessHandle Start(SafeFileHandle ready, bool startsPrograms)
    {
        SystemCalls.ProcessInformation created;
        using (ready)
        {
            created = CreateSuspended(ready.DangerousGetHandle());
        }

        SafeProcessHandle process;
        try
        {
            if (IsProtected && !startsPrograms)
            {
                AccessList.ApplyToTokenOf(created.Process);
            }

            // The handle of a creator has every right, whatever the list says, so it is exchanged before the process runs.
            var self = SystemCalls.GetCurrentProcess();
            SystemCalls.Require(SystemCalls.DuplicateHandle(self, created.Process, self, out process, WaitAndEnd, 0, 0));
            if (SystemCalls.ResumeThread(created.Thread) == uint.MaxValue)
            {
                SystemCalls.Require(0);
            }
        }
        catch
        {
            _ = SystemCalls.TerminateProcess(created.Process, 1);
            throw;
        }
        finally
        {
            _ = SystemCalls.CloseHandle(created.Thread);
            _ = SystemCalls.CloseHandle(created.Process);
        }

        return process;
    }

    private static SystemCalls.ProcessInformation CreateSuspended(nint ready)
    {
        var (input, output, error) = (StandardStream.Input.Handle, StandardStream.Output.Handle, StandardStream.Error.Handle);
        nint[] handles = [.. new[] { ready, input, output, error }.Where(StandardStream.IsUsable).Distinct()];
        foreach (var handle in handles)
        {
            const uint inherit = 1;
            SystemCalls.Require(SystemCalls.SetHandleInformation(handle, inherit, inherit));
        }

        // Word for word what the user typed. Taking it apart and putting it together again could change an argument.
        char[] commandLine = [.. new string(SystemCalls.GetCommandLineW()), '\0'];
        char[] environment = ToBlock(CreateEnvironment(ready));
        var mitigations = Mitigations;
        var attributes = new byte[256];
        var size = (nuint)attributes.Length;

        fixed (byte* list = attributes, processList = AccessList.ForProcess, threadList = AccessList.ForThread)
        fixed (char* command = commandLine, variables = environment)
        fixed (nint* inherited = handles)
        {
            SystemCalls.Require(SystemCalls.InitializeProcThreadAttributeList(list, IsProtected ? 2u : 1u, 0, ref size));
            try
            {
                SystemCalls.Require(SystemCalls.UpdateProcThreadAttribute(
                    list, 0, HandleList, inherited, (nuint)(handles.Length * sizeof(nint)), 0, 0));
                if (IsProtected)
                {
                    SystemCalls.Require(SystemCalls.UpdateProcThreadAttribute(
                        list, 0, MitigationPolicy, &mitigations, sizeof(ulong), 0, 0));
                }

                var startup = new SystemCalls.StartupInfo
                {
                    Size = (uint)sizeof(SystemCalls.StartupInfo),
                    Flags = UseStandardHandles,
                    StandardInput = input,
                    StandardOutput = output,
                    StandardError = error,
                    Attributes = list,
                };
                var ofProcess = new SystemCalls.SecurityAttributes
                {
                    Length = (uint)sizeof(SystemCalls.SecurityAttributes), Descriptor = processList,
                };
                var ofThread = new SystemCalls.SecurityAttributes
                {
                    Length = (uint)sizeof(SystemCalls.SecurityAttributes), Descriptor = threadList,
                };
                SystemCalls.Require(SystemCalls.CreateProcessW(
                    Environment.ProcessPath!, command, IsProtected ? &ofProcess : null, IsProtected ? &ofThread : null,
                    inheritHandles: 1,
                    Suspended | UnicodeEnvironment | ExtendedStartupInfo | (HasConsole() ? 0 : WithoutConsole),
                    variables, directory: null, &startup, out var created));
                return created;
            }
            finally
            {
                SystemCalls.DeleteProcThreadAttributeList(list);
            }
        }
    }

    /// <summary>
    /// Without a console of its own to pass on, Windows would open a new window for the protected process. Whoever started
    /// this program without a terminal would make the broker ask for a passphrase there.
    /// </summary>
    private static bool HasConsole()
    {
        using var screen = WindowsConsole.Open(WindowsConsole.Output);
        return !screen.IsInvalid;
    }

    private static Dictionary<string, string> CreateEnvironment(nint ready)
    {
        var variables = IsProtected
            ? WindowsEnvironment.Build(Environment.GetEnvironmentVariable)
            : Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(
                entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.OrdinalIgnoreCase);
        variables[LaunchedProcess.ReadyVariable] = ready.ToString(CultureInfo.InvariantCulture);
        return variables;
    }

    /// <summary>The form Windows expects: sorted entries that each end with a zero, and one more zero at the end.</summary>
    private static char[] ToBlock(Dictionary<string, string> variables) =>
    [
        .. variables.OrderBy(variable => variable.Key, StringComparer.OrdinalIgnoreCase)
            .SelectMany(variable => $"{variable.Key}={variable.Value}\0"),
        '\0',
    ];

    /// <summary>Returns false when the process ended without a signal.</summary>
    private static bool WaitForSignal(SafeFileHandle ready)
    {
        try
        {
            using var signal = new FileStream(ready, FileAccess.Read, bufferSize: 0);
            return signal.ReadByte() >= 0;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
