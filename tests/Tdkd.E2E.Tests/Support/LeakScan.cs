using System.Text;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Support;

/// <summary>Looks for a secret in what programs printed and stored, in the encodings a .NET program could leak it in.</summary>
internal static class LeakScan
{
    public static bool IsIn(SentinelKey secret, ReadOnlySpan<byte> content)
    {
        var random = secret.Value.AsSpan()[(secret.Value.LastIndexOf('-') + 1)..];

        // Base64 shows the same bytes in three ways, depending on what stands in front of them.
        for (var offset = 0; offset < 3; offset++)
        {
            var encoded = Convert.ToBase64String([.. new byte[offset], .. Encoding.ASCII.GetBytes(random.ToString())]);
            if (content.IndexOf(Encoding.ASCII.GetBytes(encoded[4..^4])) >= 0)
            {
                return true;
            }
        }

        return secret.IsIn(content) || content.IndexOf(Encoding.Unicode.GetBytes(random.ToString())) >= 0;
    }

    /// <summary>The same for a file that is too large to be read at once, such as a memory dump.</summary>
    public static bool IsInLargeFile(SentinelKey secret, string path)
    {
        const int overlap = 1024; // longer than any form of a secret
        var buffer = new byte[(16 << 20) + overlap];
        using var file = File.OpenRead(path);
        var kept = 0;
        int count;
        while ((count = file.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            var content = buffer.AsSpan(0, kept + count);
            if (IsIn(secret, content))
            {
                return true;
            }

            kept = Math.Min(overlap, content.Length);
            content[^kept..].CopyTo(buffer);
        }

        return false;
    }

    /// <summary>Names the files below a directory that hold one of the secrets. Every file has to be readable.</summary>
    public static IReadOnlyList<string> FilesWith(string directory, params SentinelKey[] secrets) =>
    [
        .. FilesBelow(directory).Where(file =>
        {
            var content = SharedFile.ReadAllBytes(file);
            return secrets.Any(secret => IsIn(secret, content));
        }),
    ];

    /// <summary>
    /// Every file with content, hidden ones included. A socket has no content and cannot be opened. Windows has none, and may
    /// still show no length for a file that is being written, such as the audit log.
    /// </summary>
    public static IEnumerable<string> FilesBelow(string directory) =>
        new DirectoryInfo(directory)
            .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Where(file => OperatingSystem.IsWindows() || file.Length > 0)
            .Select(file => file.FullName);
}
