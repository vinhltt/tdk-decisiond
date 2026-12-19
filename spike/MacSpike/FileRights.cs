using System.Runtime.InteropServices;

namespace MacSpike;

/// <summary>Creates files the way the broker does: after umask, and with the rights of the account of the service.</summary>
internal static partial class FileRights
{
    public static int Run(IReadOnlyDictionary<string, string> options)
    {
        var folder = options["--folder"];
        Create(folder, "before-umask");
        _ = umask(0b000_111_111);
        Create(folder, "after-umask");
        if (options.TryGetValue("--act-as", out var account))
        {
            var ids = account.Split(':');
            Console.WriteLine($"act: {setegid(uint.Parse(ids[1]))} {seteuid(uint.Parse(ids[0]))}");

            // Another thread, because the rights have to change for all of them.
            var worker = new Thread(() => Create(folder, "as-service"));
            worker.Start();
            worker.Join();
            Console.WriteLine($"read a file of root: {TryRead(options["--file-of-root"])}");
            Console.WriteLine($"return: {seteuid(0)} {setegid(0)}");
            Create(folder, "as-root-again");
            Console.WriteLine($"read a file of root: {TryRead(options["--file-of-root"])}");
        }

        foreach (var file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
        {
            Console.WriteLine($"{Path.GetFileName(file)}: {File.GetUnixFileMode(file)}");
        }

        return 0;
    }

    private static void Create(string folder, string name) => File.WriteAllText(Path.Combine(folder, name), "sample");

    private static string TryRead(string path)
    {
        try
        {
            return $"{File.ReadAllText(path).Length} characters";
        }
        catch (UnauthorizedAccessException)
        {
            return "refused";
        }
    }

    // mode_t has 16 bits on macOS; the kernel reads only those.
    [LibraryImport("libc")]
    private static partial uint umask(uint mask);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int seteuid(uint user);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setegid(uint group);
}
