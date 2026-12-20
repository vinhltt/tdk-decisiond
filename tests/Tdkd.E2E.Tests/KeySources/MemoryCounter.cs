using System.Runtime.Versioning;
using Tdkd.E2E.Tests.MacOS;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.KeySources;

/// <summary>
/// Counts the copies of a secret in everything a process can write to, as bytes and as the text of the runtime.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class MemoryCounter : IDisposable
{
    private readonly MemoryReader? _reader;

    private MemoryCounter(MemoryReader? reader) => _reader = reader;

    /// <summary>
    /// On macOS this compiles and signs a program, and a compiler that was never used before can take minutes to start. So a test
    /// does it before it starts anything that does not wait that long.
    /// </summary>
    public static async Task<MemoryCounter> CreateAsync() =>
        new(OperatingSystem.IsMacOS() ? await MemoryReader.CreateAsync() : null);

    public async Task<(int Bytes, int Text)> CountAsync(int process, SentinelKey secret)
    {
        (int, int) counts;
        if (OperatingSystem.IsMacOS())
        {
            var found = await _reader!.SearchAsync(process, secret);
            Assert.True(found.Refusal is null, $"The system refuses to show the memory: {found.Refusal}");
            counts = (found.Bytes, found.Text);
        }
        else
        {
            counts = ProcessProbe.CountInMemory(process, secret);
        }

        // A process that has ended has no memory, which looks the same as one that does not hold the secret.
        Assert.True(ProcessProbe.IsRunning(process), $"The process {process} ended while its memory was searched");
        return counts;
    }

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS())
        {
            _reader?.Dispose();
        }
    }
}
