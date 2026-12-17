using Tdkd.Vault;

namespace Tdkd.Broker.Platform;

/// <summary>Reads a small file that holds a secret without leaving a second copy in memory.</summary>
internal static class SecretFile
{
    /// <summary>Far above any identity, and low enough that a wrong file cannot exhaust the memory.</summary>
    private const int MaxBytes = 64 * 1024;

    /// <returns>A pinned buffer that the caller zeroes.</returns>
    /// <exception cref="IOException">The file does not exist, cannot be read or is too large.</exception>
    /// <exception cref="UnauthorizedAccessException">This process may not read the file.</exception>
    public static byte[] Read(string path)
    {
        // Without a buffer of its own, because that one would not be zeroed.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
        if (stream.Length > MaxBytes)
        {
            throw new IOException($"{path} is too large");
        }

        var content = SecretBytes.Allocate((int)stream.Length);
        try
        {
            stream.ReadExactly(content);
            return content;
        }
        catch
        {
            SecretBytes.Zero(content);
            throw;
        }
    }
}
