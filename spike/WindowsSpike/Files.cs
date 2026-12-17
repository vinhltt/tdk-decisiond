using System.Security.AccessControl;
using System.Security.Principal;

namespace WindowsSpike;

/// <summary>What the current user can do with a path.</summary>
internal static class Files
{
    public static int Access(Arguments arguments, Report report)
    {
        if (arguments.Get("list") is { } list)
        {
            report.Try($"files.list {list}", () => $"{Directory.GetFileSystemEntries(list).Length} entries");
        }

        foreach (var path in (arguments.Get("read") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            report.Try($"files.read {path}", () =>
            {
                var content = File.ReadAllBytes(path);
                return arguments.Get("truth") is { } truth && content.AsSpan().IndexOf(File.ReadAllBytes(truth)) >= 0
                    ? "SENTINEL READ" : $"{content.Length} bytes read";
            });
        }

        foreach (var path in (arguments.Get("write") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            report.Try($"files.write {path}", () =>
            {
                using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                return "WRITABLE";
            });
        }

        foreach (var path in (arguments.Get("create-folder") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            report.Try($"files.create-folder {path}", () => Directory.CreateDirectory(path).Exists ? "CREATED" : "missing");
        }

        return 0;
    }

    /// <summary>Creates the protected data folder at a path that somebody else may have taken already.</summary>
    public static int Protect(Arguments arguments, Report report)
    {
        var path = arguments.Require("path");
        report.Add("folder.exists-before", Directory.Exists(path));
        report.Try("folder.create", () =>
        {
            ServiceHost.CreateDataFolder(path);
            return "no error";
        });
        report.Try("folder.owner", () =>
            new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(NTAccount)));
        report.Try("folder.list", () =>
            new DirectoryInfo(path).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        return 0;
    }
}
