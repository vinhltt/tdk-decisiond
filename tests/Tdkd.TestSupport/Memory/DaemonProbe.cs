using System.Text.Json;
using Tdkd.TestSupport.Helper;
using Tdkd.TestSupport.Pty;

namespace Tdkd.TestSupport.Memory;

/// <summary>What to start, what to look for in it, and where to write the findings.</summary>
public sealed record DaemonProbeOptions
{
    public required string Broker { get; init; }

    public required IReadOnlyList<string> BrokerArguments { get; init; }

    /// <summary>Tells which process serves once the broker's command has returned.</summary>
    public required string SocketPath { get; init; }

    /// <summary>File with the key that the daemon holds.</summary>
    public required string KeyFile { get; init; }

    /// <summary>File with the value of an environment variable that the broker was started with.</summary>
    public required string MarkerFile { get; init; }

    /// <summary>A command that makes the daemon use the key, so that it is in memory the way it is during normal work.</summary>
    public required IReadOnlyList<string> Warmup { get; init; }

    public required string ReportFile { get; init; }

    /// <summary>Path of <c>gdb</c>; when set, it dumps the daemon into <see cref="CoreFile"/> after the other probes.</summary>
    public string? Debugger { get; init; }

    public string? CoreFile { get; init; }
}

/// <param name="Probe">A name from <see cref="DaemonProbe"/>.</param>
/// <param name="Refused">The kernel did not allow the access at all.</param>
/// <param name="Found">The access gave the key, or for the environment the marker.</param>
public sealed record ProbeOutcome(string Probe, bool Refused, bool Found, string Detail);

public sealed record DaemonProbeReport(
    int DaemonProcessId, string PtraceScope, ulong SoftCoreLimit, IReadOnlyList<ProbeOutcome> Outcomes)
{
    public ProbeOutcome Of(string probe) => Outcomes.Single(outcome => outcome.Probe == probe);
}

/// <summary>
/// Tries to read the memory of a running broker in every way that another program of the same user has.
/// </summary>
/// <remarks>
/// Ubuntu lets a process trace only its own descendants (<c>kernel.yama.ptrace_scope=1</c>), and the daemon outlives the
/// command that started it. A probe from an unrelated process would therefore be refused whether or not the broker protects
/// itself. So the probe is a program that starts the broker and adopts the daemon when the command ends, which leaves the
/// broker's own protection as the only thing that can refuse it.
/// </remarks>
public static class DaemonProbe
{
    public const string EnvironmentFile = "environ";
    public const string MemoryMap = "maps";
    public const string MemoryFile = "mem";
    public const string ProcessRead = "process_vm_readv";
    public const string Trace = "ptrace";

    public static IReadOnlyList<string> All { get; } = [EnvironmentFile, MemoryMap, MemoryFile, ProcessRead, Trace];

    /// <summary>Returns the command to run with the pty harness. The daemon keeps running after it.</summary>
    /// <param name="optionsFile">Where to store the options; a path the caller deletes.</param>
    public static PtyCommand CommandFor(DaemonProbeOptions options, string optionsFile)
    {
        File.WriteAllText(optionsFile, JsonSerializer.Serialize(options));
        return new PtyCommand(DotnetHost.FileName, [HelperProgram.AssemblyFile, HelperProgram.ProbeDaemon, optionsFile]);
    }

    public static DaemonProbeReport ReadReport(string reportFile) =>
        JsonSerializer.Deserialize<DaemonProbeReport>(File.ReadAllText(reportFile))!;
}
