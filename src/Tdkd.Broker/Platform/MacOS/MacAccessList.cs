using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Platform.MacOS;

/// <summary>
/// The access list that macOS keeps for a file besides its owner and mode. An entry either allows or denies something to one
/// user or group.
/// </summary>
/// <remarks>The C library turns a list into a text with one entry per line:
/// <c>user:&lt;UUID&gt;:&lt;name&gt;:&lt;id&gt;:allow,&lt;flag&gt;:&lt;permission&gt;,&lt;permission&gt;</c>.</remarks>
internal static partial class MacAccessList
{
    private const int ExtendedList = 0x100; // ACL_TYPE_EXTENDED
    private const int NoSuchEntry = 2; // ENOENT

    /// <summary>What an entry may allow without letting anybody change the file or folder. All else counts as a change.</summary>
    private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
    {
        "read", "list", "list_directory", "execute", "search", "readattr", "readextattr", "readsecurity", "synchronize",
    };

    /// <summary>
    /// True when the list of a file or folder lets somebody besides this user and root change it. The entries that deny
    /// something, which macOS sets on the folders of every user, count for nothing.
    /// </summary>
    /// <exception cref="IOException">The list cannot be read.</exception>
    [SupportedOSPlatform("macos")]
    public static bool OthersCanChange(string path, uint user) => Read(path) is { } text && AllowsChangeBy(text, user);

    /// <summary>A line of another form counts as a right for everybody, because nobody knows what it allows.</summary>
    internal static bool AllowsChangeBy(string text, uint user) => text
        .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Where(line => !line.StartsWith("!#acl", StringComparison.Ordinal))
        .Any(line => line.Split(':') is not [var kind, _, _, var id, var decision, var permissions]
            || (decision.Split(',')[0] != "deny"
                && permissions.Split(',').Any(permission => !Harmless.Contains(permission))
                && !IsTrusted(kind, id, user)));

    /// <summary>The group of root is trusted as well, like in the mode of a file.</summary>
    private static bool IsTrusted(string kind, string id, uint user) =>
        uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && (number == 0 || (kind == "user" && number == user));

    [SupportedOSPlatform("macos")]
    private static string? Read(string path)
    {
        var list = acl_get_file(path, ExtendedList);
        if (list == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            return error == NoSuchEntry
                ? null
                : throw new IOException($"{path}: {Marshal.GetPInvokeErrorMessage(error)}", new Win32Exception(error));
        }

        try
        {
            var text = acl_to_text(list, out _);
            if (text == 0)
            {
                throw new IOException($"{path}: the access list cannot be read");
            }

            try
            {
                return Marshal.PtrToStringUTF8(text);
            }
            finally
            {
                _ = acl_free(text);
            }
        }
        finally
        {
            _ = acl_free(list);
        }
    }

    [LibraryImport("libc")]
    private static partial nint acl_to_text(nint list, out nint length);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint acl_get_file(string path, int type);

    [LibraryImport("libc")]
    private static partial int acl_free(nint memory);
}
