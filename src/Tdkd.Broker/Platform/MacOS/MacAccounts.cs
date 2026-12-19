using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform.MacOS;

/// <summary>
/// The accounts of a Mac. Its directory service knows them, and <c>/etc/passwd</c> lists neither the people who use the machine
/// nor the account of the broker service.
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class MacAccounts
{
    // macOS accepts an account without a home folder and a password only with a number in this range.
    private const uint FirstServiceId = 450;
    private const uint LastServiceId = 499;

    /// <summary>Far above the size of any entry.</summary>
    private const int TextSize = 64 * 1024;

    private const string DirectoryEditor = "dscl";

    /// <summary>The directory service can take a moment until it answers questions about a new account.</summary>
    private static readonly TimeSpan CreationLimit = TimeSpan.FromSeconds(15);

    public static UnixAccount? Find(string name) => Read((ref UserEntry entry, nint text, out nint found) =>
        getpwnam_r(name, ref entry, text, TextSize, out found));

    public static UnixAccount? Find(uint userId) => Read((ref UserEntry entry, nint text, out nint found) =>
        getpwuid_r(userId, ref entry, text, TextSize, out found));

    /// <summary>Creates an account that nobody can sign in with, and a group for it alone.</summary>
    /// <exception cref="CommandException">The system did not create them.</exception>
    public static UnixAccount CreateForService()
    {
        const string name = BrokerAddress.ServiceAccount;

        // A group without the account is what an installation that broke off left behind.
        if (FindGroup(name) is not { } id)
        {
            id = FindFreeId();
            SystemProgram.Require("dseditgroup", "-o", "create", "-i", $"{id}", "-r", "tdkd broker service", name);
        }

        var created = SystemProgram.Run(
            "sysadminctl",
            [
                "-addUser", name, "-UID", $"{id}", "-GID", $"{id}", "-fullName", "tdkd broker service", "-shell", "/usr/bin/false",
                "-home", "/var/empty", "-roleAccount",
            ],
            timeout: TimeSpan.FromMinutes(1));

        // The program reports success even when it created nothing.
        for (var waited = TimeSpan.Zero; waited < CreationLimit; waited += TimeSpan.FromMilliseconds(250))
        {
            if (Find(name) is { } account)
            {
                return account.GroupId == id && Find(account.UserId)?.Name == name ? account : throw new CommandException(
                    $"The account {name} shares its number or its group with another account. Remove it and run the command "
                    + "again.",
                    ExitCodes.InternalError);
            }

            Thread.Sleep(TimeSpan.FromMilliseconds(250));
        }

        throw new CommandException(
            $"The account {name} could not be created: {created.Error}", ExitCodes.InternalError);
    }

    /// <exception cref="CommandException">The system did not delete them.</exception>
    public static void DeleteForService()
    {
        Delete("Users");
        if (FindGroup(BrokerAddress.ServiceAccount) is not null)
        {
            Delete("Groups");
        }
    }

    private static void Delete(string kind)
    {
        string[] arguments = [".", "-delete", $"/{kind}/{BrokerAddress.ServiceAccount}"];
        var deleted = SystemProgram.Run(DirectoryEditor, arguments);
        if (!deleted.Succeeded)
        {
            throw new CommandException(
                $"The service is removed, but its account {BrokerAddress.ServiceAccount} is not ({deleted.Error}). macOS can keep a "
                + "terminal from changing accounts. Allow it under System Settings, Privacy & Security, Full Disk Access, and run "
                + "the command again.",
                ExitCodes.InternalError);
        }
    }

    private static uint FindFreeId()
    {
        for (var id = LastServiceId; id >= FirstServiceId; id--)
        {
            if (Find(id) is null && !GroupExists(id))
            {
                return id;
            }
        }

        throw new CommandException(
            $"This machine has no free number between {FirstServiceId} and {LastServiceId} for the account of the service.",
            ExitCodes.InternalError);
    }

    private static UnixAccount? Read(UserQuestion ask)
    {
        var text = Marshal.AllocHGlobal(TextSize);
        try
        {
            var entry = default(UserEntry);
            Check(ask(ref entry, text, out var found));
            return found == 0 ? null : new UnixAccount(Marshal.PtrToStringUTF8(entry.Name)!, entry.UserId, entry.GroupId);
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    private static uint? FindGroup(string name)
    {
        var text = Marshal.AllocHGlobal(TextSize);
        try
        {
            var entry = default(GroupEntry);
            Check(getgrnam_r(name, ref entry, text, TextSize, out var found));
            return found == 0 ? null : entry.GroupId;
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    private static bool GroupExists(uint groupId)
    {
        var text = Marshal.AllocHGlobal(TextSize);
        try
        {
            var entry = default(GroupEntry);
            Check(getgrgid_r(groupId, ref entry, text, TextSize, out var found));
            return found != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    /// <summary>These calls return the error instead of setting errno.</summary>
    private static void Check(int error)
    {
        if (error != 0)
        {
            throw new CommandException(
                $"The accounts of this machine cannot be read: {new Win32Exception(error).Message}", ExitCodes.InternalError);
        }
    }

    private delegate int UserQuestion(ref UserEntry entry, nint text, out nint found);

    /// <summary><c>struct passwd</c> on both architectures.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct UserEntry
    {
        public nint Name;
        public nint Password;
        public uint UserId;
        public uint GroupId;
        public long PasswordChange;
        public nint LoginClass;
        public nint FullName;
        public nint Home;
        public nint Shell;
        public long Expiration;
    }

    /// <summary><c>struct group</c> on both architectures.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GroupEntry
    {
        public nint Name;
        public nint Password;
        public uint GroupId;
        public nint Members;
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int getpwnam_r(string name, ref UserEntry entry, nint text, nuint size, out nint found);

    [LibraryImport("libc")]
    private static partial int getpwuid_r(uint userId, ref UserEntry entry, nint text, nuint size, out nint found);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int getgrnam_r(string name, ref GroupEntry entry, nint text, nuint size, out nint found);

    [LibraryImport("libc")]
    private static partial int getgrgid_r(uint groupId, ref GroupEntry entry, nint text, nuint size, out nint found);
}
