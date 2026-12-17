using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WindowsSpike;

internal sealed record SpawnOptions
{
    /// <summary>The only handles the child gets; empty means that it inherits nothing.</summary>
    public IReadOnlyList<nint> Handles { get; init; } = [];

    /// <summary>The whole environment of the child; null passes on this one.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Access list that the process has from its first moment.</summary>
    public string? ProcessList { get; init; }

    public string? ThreadList { get; init; }

    public uint Flags { get; init; }

    public ulong Mitigations { get; init; }

    public nint PseudoConsole { get; init; }

    /// <summary>Input, output and error; null leaves them to the system.</summary>
    public (nint Input, nint Output, nint Error)? Standard { get; init; }

    public string? Directory { get; init; }
}

/// <summary><c>CreateProcess</c> with the options that <see cref="System.Diagnostics.Process"/> does not have.</summary>
internal static unsafe class Spawner
{
    private const uint UseStandardHandles = 0x100;

    public static Native.ProcessInformation Start(string commandLine, SpawnOptions options)
    {
        var processList = options.ProcessList is null ? null : Protection.Parse(options.ProcessList);
        var threadList = options.ThreadList is null ? null : Protection.Parse(options.ThreadList);
        var handles = options.Handles.ToArray();
        var mitigations = options.Mitigations;
        var attributes = new byte[1024];
        var size = (nuint)attributes.Length;
        char[] command = [.. commandLine, '\0'];
        var environment = options.Environment is null ? null : BlockOf(options.Environment);

        fixed (byte* processDescriptor = processList, threadDescriptor = threadList, attributeList = attributes)
        fixed (char* commandText = command, environmentBlock = environment)
        fixed (nint* handleList = handles)
        {
            Protection.Check(Native.InitializeProcThreadAttributeList(attributeList, 3, 0, ref size));
            if (handles.Length > 0)
            {
                Protection.Check(Native.UpdateProcThreadAttribute(
                    attributeList, 0, Native.HandleListAttribute, handleList, (nuint)(handles.Length * sizeof(nint)), 0, 0));
            }

            if (mitigations != 0)
            {
                Protection.Check(Native.UpdateProcThreadAttribute(
                    attributeList, 0, Native.MitigationAttribute, &mitigations, sizeof(ulong), 0, 0));
            }

            if (options.PseudoConsole != 0)
            {
                Protection.Check(Native.UpdateProcThreadAttribute(
                    attributeList, 0, Native.PseudoConsoleAttribute, (void*)options.PseudoConsole, (nuint)sizeof(nint), 0, 0));
            }

            var startup = new Native.StartupInfoEx { Attributes = (nint)attributeList };
            startup.Info.Size = (uint)sizeof(Native.StartupInfoEx);
            if (options.Standard is { } standard)
            {
                startup.Info.Flags = UseStandardHandles;
                startup.Info.StandardInput = standard.Input;
                startup.Info.StandardOutput = standard.Output;
                startup.Info.StandardError = standard.Error;
            }

            var processAttributes = new Native.SecurityAttributes
            {
                Length = (uint)sizeof(Native.SecurityAttributes), Descriptor = processDescriptor,
            };
            var threadAttributes = new Native.SecurityAttributes
            {
                Length = (uint)sizeof(Native.SecurityAttributes), Descriptor = threadDescriptor,
            };
            var created = Native.CreateProcessW(
                null, commandText,
                processList is null ? null : &processAttributes,
                threadList is null ? null : &threadAttributes,
                handles.Length > 0 ? 1 : 0,
                options.Flags | Native.ExtendedStartupInfo | Native.CreateUnicodeEnvironment,
                environmentBlock, options.Directory, &startup, out var information);
            if (created == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            return information;
        }
    }

    /// <summary>Returns the exit code, or null when the process still runs after the time.</summary>
    public static uint? WaitForExit(nint process, uint milliseconds)
    {
        if (Native.WaitForSingleObject(process, milliseconds) != 0)
        {
            return null;
        }

        Protection.Check(Native.GetExitCodeProcess(process, out var code));
        return code;
    }

    public static (nint Read, nint Write) CreatePipe()
    {
        Protection.Check(Native.CreatePipe(out var read, out var write, null, 0));
        return (read, write);
    }

    public static nint Inheritable(nint handle)
    {
        Protection.Check(Native.SetHandleInformation(handle, 1, 1));
        return handle;
    }

    private static char[] BlockOf(IReadOnlyDictionary<string, string> variables) =>
    [
        .. variables.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .SelectMany(pair => $"{pair.Key}={pair.Value}\0"),
        '\0', '\0',
    ];
}
