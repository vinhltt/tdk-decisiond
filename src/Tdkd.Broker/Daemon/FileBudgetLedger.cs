using System.Text.Json;
using System.Text.Json.Serialization;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Daemon;

/// <summary>Content of the file behind <see cref="FileBudgetLedger"/>. It holds names and numbers, and nothing secret.</summary>
internal sealed record StoredBudget
{
    public const int CurrentSchemaVersion = 1;

    public required int SchemaVersion { get; init; }

    public required IReadOnlyList<StoredUsage> Usage { get; init; }
}

internal sealed record StoredUsage(string Profile, string Binding, DateOnly Day, long Requests, long InputTokens);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(StoredBudget))]
internal sealed partial class BudgetJsonContext : JsonSerializerContext;

/// <summary>
/// The budget ledger of the service. Every count, with the tokens that are booked for the request, is on disk before the
/// request it stands for is sent, so a restart, a crash or a power loss never gives a used budget back.
/// </summary>
/// <remarks>
/// A file that cannot be read or written stops the broker from serving. Counting from zero instead would turn "damage the
/// file" into a way around the limits.
/// </remarks>
internal sealed class FileBudgetLedger : IBudgetLedger
{
    public const string FileName = "budget.json";

    /// <summary>Far above any real file, and low enough that a wrong one cannot exhaust the memory.</summary>
    private const int MaxFileBytes = 16 * 1024 * 1024;

    private readonly string _file;
    private readonly InMemoryBudgetLedger _usage;
    private readonly Lock _gate = new();

    private FileBudgetLedger(string file, InMemoryBudgetLedger usage)
    {
        _file = file;
        _usage = usage;
    }

    /// <summary>Reads the file, or starts a new one when there is none, and proves that it can be written.</summary>
    /// <exception cref="BudgetLedgerException">The file is damaged, or cannot be read or written.</exception>
    public static FileBudgetLedger Open(string directory, TimeProvider clock)
    {
        var file = Path.Combine(directory, FileName);
        var usage = new InMemoryBudgetLedger(clock);
        foreach (var entry in Read(file))
        {
            usage.Restore(
                new BudgetKey(entry.Profile, entry.Binding), new BudgetUsage(entry.Day, entry.Requests, entry.InputTokens));
        }

        var ledger = new FileBudgetLedger(file, usage);
        ledger.Save();
        return ledger;
    }

    public CountedRequest? TryCountRequest(BudgetKey key, BudgetLimit limit, long expectedTokens)
    {
        lock (_gate)
        {
            var counted = _usage.TryCountRequest(key, limit, expectedTokens);
            if (counted is not null)
            {
                Save();
            }

            return counted;
        }
    }

    public void SetInputTokens(CountedRequest request, long tokens)
    {
        lock (_gate)
        {
            _usage.SetInputTokens(request, tokens);
            try
            {
                Save();
            }
            catch (BudgetLedgerException)
            {
                // Kept in memory. The next request is counted by a write of everything, and is not sent when that fails.
            }
        }
    }

    public BudgetUsage GetUsage(BudgetKey key) => _usage.GetUsage(key);

    public void Restore(BudgetKey key, BudgetUsage usage)
    {
        lock (_gate)
        {
            _usage.Restore(key, usage);
            Save();
        }
    }

    private static IReadOnlyList<StoredUsage> Read(string file)
    {
        byte[] content;
        try
        {
            if (new FileInfo(file) is { Exists: true, Length: > MaxFileBytes })
            {
                throw Damaged(file);
            }

            content = File.ReadAllBytes(file);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BudgetLedgerException($"{file} cannot be read, and keys are not used without it", exception);
        }

        try
        {
            var stored = JsonSerializer.Deserialize(content, BudgetJsonContext.Default.StoredBudget);
            return stored is { SchemaVersion: StoredBudget.CurrentSchemaVersion }
                && stored.Usage.All(entry => entry is { Requests: >= 0, InputTokens: >= 0 })
                    ? stored.Usage
                    : throw Damaged(file);
        }
        catch (JsonException exception)
        {
            throw Damaged(file, exception);
        }
    }

    private void Save()
    {
        var stored = new StoredBudget
        {
            SchemaVersion = StoredBudget.CurrentSchemaVersion,
            Usage =
            [
                .. _usage.Snapshot().Select(entry => new StoredUsage(
                    entry.Key.Profile, entry.Key.Binding, entry.Usage.Day, entry.Usage.Requests, entry.Usage.InputTokens)),
            ],
        };
        try
        {
            PrivateFile.Replace(_file, JsonSerializer.SerializeToUtf8Bytes(stored, BudgetJsonContext.Default.StoredBudget));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BudgetLedgerException($"{_file} cannot be written, and keys are not used without it", exception);
        }
    }

    private static BudgetLedgerException Damaged(string file, Exception? cause = null) => new(
        $"{file} is damaged. Nothing is served with it, because the used budget would count from zero again. To accept that, "
        + "delete the file and start the service again.",
        cause);
}
