using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Commands;

namespace Tdkd.Broker.Platform.MacOS;

/// <summary>
/// The access list that macOS keeps for a file besides its owner and mode. An entry either allows or denies something to one
/// user or group.
/// </summary>
/// <remarks>The C library turns a list into a text with one entry per line and back:
/// <c>user:&lt;UUID&gt;:&lt;name&gt;:&lt;id&gt;:allow,&lt;flag&gt;:&lt;permission&gt;,&lt;permission&gt;</c>.</remarks>
internal static partial class MacAccessList
{
    private const string Header = "!#acl 1";
    private const int ExtendedList = 0x100; // ACL_TYPE_EXTENDED
    private const int NoSuchEntry = 2; // ENOENT
    private const int IdSize = 16; // uuid_t

    /// <summary>What an entry may allow without letting anybody change the file or folder. All else counts as a change.</summary>
    private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
    {
        "read", "list", "list_directory", "execute", "search", "readattr", "readextattr", "readsecurity", "synchronize",
    };

    /// <summary>
    /// Lets named users read from and write to a file or socket that its mode keeps closed. A user who is not named gets the
    /// same answer from the kernel as for any other file they may not open.
    /// </summary>
    /// <returns>False when the file system has no access lists.</returns>
    [SupportedOSPlatform("macos")]
    public static bool TryAdmit(string path, IEnumerable<uint> users)
    {
        var text = new StringBuilder(Header).Append('\n');
        foreach (var user in users.Order())
        {
            var id = new byte[IdSize];
            if (mbr_uid_to_uuid(user, ref id[0]) != 0)
            {
                return false;
            }

            text.Append(Entry(user, new Guid(id, bigEndian: true)));
        }

        var list = acl_from_text(text.ToString());
        if (list == 0)
        {
            return false;
        }

        try
        {
            return acl_set_file(path, ExtendedList, list) == 0;
        }
        finally
        {
            _ = acl_free(list);
        }
    }

    /// <summary>
    /// True when the list of a file or folder lets somebody besides this user and root change it. The entries that deny
    /// something, which macOS sets on the folders of every user, count for nothing.
    /// </summary>
    /// <exception cref="IOException">The list cannot be read.</exception>
    [SupportedOSPlatform("macos")]
    public static bool OthersCanChange(string path, uint user) => Read(path) is { } text && AllowsChangeBy(text, user);

    /// <summary>
    /// True when the list of a file or folder allows anything to somebody besides this user and root, reading included. macOS asks
    /// the list before the mode, so such an entry opens a file that its mode keeps closed.
    /// </summary>
    /// <remarks>Anybody may look at the list of a folder that they can find.</remarks>
    /// <exception cref="IOException">The list cannot be read.</exception>
    [SupportedOSPlatform("macos")]
    public static bool AdmitsOthers(string path, uint user) => Read(path) is { } text && AllowsAnythingTo(text, user);

    /// <summary>Takes the lists of files and folders away, so that only their modes count.</summary>
    /// <exception cref="CommandException">The system did not do it.</exception>
    [SupportedOSPlatform("macos")]
    public static void Remove(params string[] paths) => SystemProgram.Require("chmod", ["-N", .. paths]);

    internal static string Entry(uint user, Guid id) =>
        string.Create(CultureInfo.InvariantCulture, $"user:{id.ToString().ToUpperInvariant()}::{user}:allow:read,write\n");

    /// <summary>A line of another form counts as a right for everybody, because nobody knows what it allows.</summary>
    internal static bool AllowsChangeBy(string text, uint user) =>
        Allows(text, user, permissions => permissions.Split(',').Any(permission => !Harmless.Contains(permission)));

    /// <inheritdoc cref="AllowsChangeBy"/>
    internal static bool AllowsAnythingTo(string text, uint user) => Allows(text, user, _ => true);

    private static bool Allows(string text, uint user, Func<string, bool> matters) => text
        .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Where(line => !line.StartsWith("!#acl", StringComparison.Ordinal))
        .Any(line => line.Split(':') is not [var kind, _, _, var id, var decision, var permissions]
            || (decision.Split(',')[0] != "deny" && matters(permissions) && !IsTrusted(kind, id, user)));

    /// <summary>
    /// Only root and this user, as users. No group is trusted, not even the one of root: who is in it is kept in the directory
    /// service of macOS, which this program does not read.
    /// </summary>
    private static bool IsTrusted(string kind, string id, uint user) =>
        kind == "user"
        && uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && (number == UnixIdentity.Root || number == user);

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
    private static partial int mbr_uid_to_uuid(uint user, ref byte id);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint acl_from_text(string text);

    [LibraryImport("libc")]
    private static partial nint acl_to_text(nint list, out nint length);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint acl_get_file(string path, int type);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int acl_set_file(string path, int type, nint list);

    [LibraryImport("libc")]
    private static partial int acl_free(nint memory);
}
