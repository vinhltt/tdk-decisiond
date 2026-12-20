using System.Collections;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.TestSupport.Windows;

/// <summary>How a program gets its console.</summary>
internal enum ConsoleKind
{
    /// <summary>The console of this process.</summary>
    Shared,

    /// <summary>A new console without a window, as most programs give to the commands they run.</summary>
    WithoutWindow,

    /// <summary>No console at all.</summary>
    None,
}

/// <summary>Input, output and error of a program. Zero means that it gets none.</summary>
internal sealed record StandardHandles(nint Input, nint Output, nint Error);

/// <summary>Starts a program with the choices that <see cref="System.Diagnostics.Process"/> does not offer.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsProcess : IDisposable
{
    private const uint UseStandardHandles = 0x100;
    private const uint UnicodeEnvironment = 0x400;
    private const uint ExtendedStartupInfo = 0x80000;
    private const uint DetachedProcess = 0x8;
    private const uint NoWindow = 0x8000000;

    private const nint HandleList = 0x00020002; // PROC_THREAD_ATTRIBUTE_HANDLE_LIST
    private const nint PseudoConsole = 0x00020016; // PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE

    private readonly SafeProcessHandle _process;

    private WindowsProcess(SafeProcessHandle process, uint processId)
    {
        _process = process;
        ProcessId = (int)processId;
    }

    public int ProcessId { get; }

    public int ExitCode
    {
        get
        {
            WindowsCalls.Require(WindowsCalls.GetExitCodeProcess(_process, out var exitCode));
            return (int)exitCode;
        }
    }

    /// <param name="standard">The only handles that the program inherits.</param>
    /// <param name="pseudoConsole">The console of the program, or zero to choose it with <paramref name="console"/>.</param>
    /// <param name="variables">Added to this process's environment; a null value removes the variable.</param>
    public static unsafe WindowsProcess Start(
        string fileName,
        IEnumerable<string> arguments,
        StandardHandles standard,
        ConsoleKind console = ConsoleKind.Shared,
        nint pseudoConsole = 0,
        IReadOnlyDictionary<string, string?>? variables = null,
        string? directory = null)
    {
        char[] commandLine = [.. CommandLineOf([fileName, .. arguments]), '\0'];
        var environment = EnvironmentWith(variables ?? new Dictionary<string, string?>());
        nint[] handles =
            [.. new[] { standard.Input, standard.Output, standard.Error }.Where(handle => handle is not 0 and not -1).Distinct()];
        foreach (var handle in handles)
        {
            const uint inherit = 1;
            WindowsCalls.Require(WindowsCalls.SetHandleInformation(handle, inherit, inherit));
        }

        // Whether Ctrl-C is ignored is inherited, and some build servers start everything that way. A terminal does not.
        WindowsCalls.Require(WindowsCalls.SetConsoleCtrlHandler(0, 0));

        var attributes = new byte[256];
        var size = (nuint)attributes.Length;
        fixed (byte* list = attributes)
        fixed (char* command = commandLine, block = environment)
        fixed (nint* inherited = handles)
        {
            WindowsCalls.Require(WindowsCalls.InitializeProcThreadAttributeList(list, 2, 0, ref size));
            try
            {
                if (handles.Length > 0)
                {
                    WindowsCalls.Require(WindowsCalls.UpdateProcThreadAttribute(
                        list, 0, HandleList, inherited, (nuint)(handles.Length * sizeof(nint)), 0, 0));
                }

                if (pseudoConsole != 0)
                {
                    WindowsCalls.Require(WindowsCalls.UpdateProcThreadAttribute(
                        list, 0, PseudoConsole, (void*)pseudoConsole, (nuint)sizeof(nint), 0, 0));
                }

                // Streams that are missing have to be said so. Otherwise the program would use those of this process.
                var startup = new WindowsCalls.StartupInfo
                {
                    Size = (uint)sizeof(WindowsCalls.StartupInfo),
                    Flags = UseStandardHandles,
                    StandardInput = standard.Input,
                    StandardOutput = standard.Output,
                    StandardError = standard.Error,
                    Attributes = list,
                };
                var flags = UnicodeEnvironment | ExtendedStartupInfo | console switch
                {
                    ConsoleKind.WithoutWindow => NoWindow,
                    ConsoleKind.None => DetachedProcess,
                    _ => 0,
                };
                WindowsCalls.Require(WindowsCalls.CreateProcessW(
                    null, command, 0, 0, handles.Length > 0 ? 1 : 0, flags, block, directory, &startup, out var created));
                _ = WindowsCalls.CloseHandle(created.Thread);
                return new WindowsProcess(new SafeProcessHandle(created.Process, ownsHandle: true), created.ProcessId);
            }
            finally
            {
                WindowsCalls.DeleteProcThreadAttributeList(list);
            }
        }
    }

    public async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        const uint stillRunning = 258; // WAIT_TIMEOUT
        while (WindowsCalls.WaitForSingleObject(_process, 0) == stillRunning)
        {
            await Task.Delay(10, cancellationToken);
        }
    }

    public void Kill() => _ = WindowsCalls.TerminateProcess(_process, 1);

    public void Dispose() => _process.Dispose();

    /// <summary>Quotes the words so that the C runtime, and with it .NET, takes them apart again as they were.</summary>
    private static string CommandLineOf(IEnumerable<string> words)
    {
        var text = new StringBuilder();
        foreach (var word in words)
        {
            text.Append(text.Length == 0 ? "" : " ").Append('"');
            var backslashes = 0;
            foreach (var character in word)
            {
                if (character == '"')
                {
                    // Backslashes are ordinary characters, except before a quote.
                    text.Append('\\', backslashes + 1);
                }

                backslashes = character == '\\' ? backslashes + 1 : 0;
                text.Append(character);
            }

            text.Append('\\', backslashes).Append('"');
        }

        return text.ToString();
    }

    private static char[] EnvironmentWith(IReadOnlyDictionary<string, string?> variables)
    {
        var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
        {
            all[(string)variable.Key] = (string)variable.Value!;
        }

        foreach (var (name, value) in variables)
        {
            if (value is null)
            {
                all.Remove(name);
            }
            else
            {
                all[name] = value;
            }
        }

        return [.. all.SelectMany(variable => $"{variable.Key}={variable.Value}\0"), '\0'];
    }
}
