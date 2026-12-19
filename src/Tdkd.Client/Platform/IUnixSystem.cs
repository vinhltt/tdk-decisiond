using System.Runtime.Versioning;

namespace Tdkd.Client.Platform;

/// <summary>The facts of a Linux or macOS machine that the client looks at; replaced by fixed data in tests.</summary>
internal interface IUnixSystem
{
    uint UserId { get; }

    /// <summary>Primary and supplementary groups of this process.</summary>
    IReadOnlyList<uint> GroupIds { get; }

    /// <summary>Returns the text of a system file, or null when it does not exist or cannot be read.</summary>
    string? ReadFile(string path);

    /// <summary>Returns null when the machine has no user of that name.</summary>
    uint? FindUserId(string name);
}

/// <summary>The machine this process runs on.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class UnixSystem : IUnixSystem
{
    public uint UserId => LibC.UserId;

    public IReadOnlyList<uint> GroupIds => LibC.GroupIds();

    public string? ReadFile(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// macOS keeps its accounts in a directory service and not in a file. The static program for Linux cannot ask one, and the
    /// account of the broker service is in the file there.
    /// </summary>
    public uint? FindUserId(string name) =>
        OperatingSystem.IsMacOS() ? LibC.FindUserId(name) : this.ReadAccounts().FindUserId(name);
}

internal static class UnixSystemExtensions
{
    public static UnixAccounts ReadAccounts(this IUnixSystem system) =>
        new(system.ReadFile("/etc/passwd"), system.ReadFile("/etc/group"));
}
