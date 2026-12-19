using System.Runtime.InteropServices;

namespace MacSpike;

/// <summary>Looks up accounts, acts as one and lets one into a file, each with calls of the C library only.</summary>
internal static partial class Accounts
{
    private const int ExtendedList = 0x100; // ACL_TYPE_EXTENDED

    public static int Run(IReadOnlyDictionary<string, string> options)
    {
        if (options.TryGetValue("--name", out var name))
        {
            Console.WriteLine(Find(name) is { } found ? $"uid={found.UserId} gid={found.GroupId}" : "not found");
        }

        if (options.TryGetValue("--admit", out var admitted))
        {
            Admit(options["--file"], uint.Parse(admitted));
        }

        if (options.TryGetValue("--read-as", out var account))
        {
            var ids = account.Split(':').Select(uint.Parse).ToArray();
            if (options.ContainsKey("--own-groups-only"))
            {
                Check(setgroups(1, ref ids[1]));
            }

            Check(setegid(ids[1]));
            Check(seteuid(ids[0]));
            Console.Write($"groups={string.Join(',', Groups())} ");
            foreach (var file in options["--file"].Split(','))
            {
                Console.Write($"{Path.GetFileName(file)}={TryRead(file)} ");
            }

            Check(seteuid(0));
            Check(setegid(0));
            Check(initgroups("root", 0));
            Console.WriteLine($"after the return: groups={string.Join(',', Groups())}");
        }

        return 0;
    }

    /// <summary>Asks the directory service through the C library, which knows every account of the machine.</summary>
    private static (uint UserId, uint GroupId)? Find(string name)
    {
        var entry = new byte[256];
        var text = new byte[16 * 1024];
        Check(getpwnam_r(name, ref entry[0], ref text[0], (nuint)text.Length, out var result));

        // struct passwd starts with two pointers, then come the two numbers.
        return result == 0 ? null : (BitConverter.ToUInt32(entry, 16), BitConverter.ToUInt32(entry, 20));
    }

    private static void Admit(string path, uint user)
    {
        var id = new byte[16];
        Check(mbr_uid_to_uuid(user, ref id[0]));
        var list = acl_from_text($"!#acl 1\nuser:{new Guid(id, bigEndian: true).ToString().ToUpperInvariant()}::{user}:allow:read,write\n");
        if (list == 0)
        {
            throw new IOException($"acl_from_text: {Marshal.GetLastPInvokeErrorMessage()}");
        }

        try
        {
            Check(acl_set_file(path, ExtendedList, list));
        }
        finally
        {
            _ = acl_free(list);
        }
    }

    private static int[] Groups()
    {
        var groups = new int[64];
        var count = getgroups(groups.Length, ref groups[0]);
        Check(count < 0 ? -1 : 0);
        return groups[..count];
    }

    private static string TryRead(string path)
    {
        try
        {
            return $"read:{File.ReadAllText(path).Length}";
        }
        catch (UnauthorizedAccessException)
        {
            return "refused";
        }
    }

    private static void Check(int result)
    {
        if (result != 0)
        {
            throw new IOException($"{result}: {Marshal.GetLastPInvokeErrorMessage()}");
        }
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int getpwnam_r(string name, ref byte entry, ref byte text, nuint size, out nint result);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int mbr_uid_to_uuid(uint user, ref byte id);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint acl_from_text(string text);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int acl_set_file(string path, int type, nint list);

    [LibraryImport("libc")]
    private static partial int acl_free(nint list);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getgroups(int size, ref int groups);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setgroups(int size, ref uint groups);

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int initgroups(string name, int group);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int seteuid(uint user);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setegid(uint group);
}
