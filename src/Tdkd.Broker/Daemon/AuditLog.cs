using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// One line of the audit log. It records that a call happened and how it ended, never what was said: there is no field
/// for a body, a header or a key. Profile, binding, method and path come from the broker's own table, not from the
/// request; the caller's process id and working directory come from the kernel.
/// </summary>
internal sealed record AuditEntry
{
    public const string Forward = "forward";
    public const string Started = "started";
    public const string Stopped = "stopped";

    public const string UsageReported = "reported";
    public const string UsageUnknown = "unknown";

    public required DateTimeOffset Time { get; init; }

    public required string Event { get; init; }

    public string? Profile { get; init; }

    public string? Binding { get; init; }

    public string? Method { get; init; }

    /// <summary>The route as the table lists it, so an account id never appears.</summary>
    public string? Path { get; init; }

    /// <summary>Status the upstream answered with; absent when the request never got an answer.</summary>
    public int? UpstreamStatus { get; init; }

    /// <summary>Broker error code when the broker itself ended the call; for <see cref="Stopped"/>, the reason.</summary>
    public string? Error { get; init; }

    public long? InputTokens { get; init; }

    /// <summary>
    /// <see cref="UsageUnknown"/> when the upstream answered without a readable token count: the request was counted, the
    /// tokens could not be.
    /// </summary>
    public string? Usage { get; init; }

    public int? CallerPid { get; init; }

    public string? CallerCwd { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AuditEntry))]
internal sealed partial class DaemonJsonContext : JsonSerializerContext;

internal interface IAuditLog
{
    /// <exception cref="IOException">The entry could not be stored.</exception>
    void Write(AuditEntry entry);
}

/// <summary>Appends entries as JSON lines to a file only the user can read.</summary>
internal sealed class FileAuditLog : IAuditLog, IDisposable
{
    public const string FileName = "audit.log";

    private const UnixFileMode OwnerDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly AppendOnlyFile _file;
    private readonly Lock _gate = new();

    private FileAuditLog(AppendOnlyFile file) => _file = file;

    /// <exception cref="IOException">The file cannot be opened for appending.</exception>
    public static FileAuditLog Open(string stateDirectory)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(stateDirectory);
            }
            else
            {
                Directory.CreateDirectory(stateDirectory, OwnerDirectory);
            }
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new IOException("The folder of the audit log cannot be created", exception);
        }

        return new FileAuditLog(AppendOnlyFile.Open(Path.Combine(stateDirectory, FileName)));
    }

    public void Write(AuditEntry entry)
    {
        byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(entry, DaemonJsonContext.Default.AuditEntry), (byte)'\n'];
        lock (_gate)
        {
            // One write per entry: the kernel appends it as a whole, so the lines of two brokers never mix.
            _file.Append(line);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _file.Dispose();
        }
    }
}
