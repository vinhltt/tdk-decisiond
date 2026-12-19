using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>The accounts that have to do with the service: the users who may use it, and its own.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsAccounts
{
    /// <summary>
    /// Returns null when Windows knows no user of that name. A group is none: the service compares the account of a caller, and
    /// a group on its list would let nobody in.
    /// </summary>
    /// <exception cref="Win32Exception">Windows could not look for it, for example because no domain controller answers.</exception>
    public static SecurityIdentifier? FindUser(string name)
    {
        const int noSuchName = 1332; // ERROR_NONE_MAPPED
        const int user = 1; // SidTypeUser
        const int largestDomain = 256;
        var identifier = stackalloc byte[SecurityIdentifier.MaxBinaryLength];
        var domain = stackalloc char[largestDomain];
        uint identifierLength = (uint)SecurityIdentifier.MaxBinaryLength;
        uint domainLength = largestDomain;
        if (LookupAccountNameW(null, name, identifier, ref identifierLength, domain, ref domainLength, out var kind) == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            return error == noSuchName ? null : throw new Win32Exception(error);
        }

        return kind == user ? new SecurityIdentifier((nint)identifier) : null;
    }

    /// <summary>Returns null when the account has no name any more, or it cannot be asked for.</summary>
    public static string? NameOf(SecurityIdentifier account)
    {
        try
        {
            return account.Translate(typeof(NTAccount)).Value;
        }
        catch (SystemException)
        {
            // Every failure of this call is one. The name is only shown, and the identifier takes its place.
            return null;
        }
    }

    /// <summary>
    /// The user who is logged on to this session. Somebody who works without administrator rights and enters the password of
    /// an administrator runs this process as that administrator, and not as the user who wants to use the service.
    /// </summary>
    /// <returns>The account of this process when nobody is logged on, as in a session through SSH.</returns>
    public static SecurityIdentifier OfSession()
    {
        const int userName = 5; // WTSUserName
        const int domainName = 7; // WTSDomainName
        try
        {
            if (AskSession(userName) is { Length: > 0 } user && AskSession(domainName) is { } domain
                && FindUser($@"{domain}\{user}") is { } account)
            {
                return account;
            }
        }
        catch (Win32Exception)
        {
            // It only fills in a default, and the command shows whom it took.
        }

        return BrokerPipe.OwnAccount;
    }

    /// <summary>
    /// Deletes the folder and the settings that Windows made for the account of the service when it first ran. Nothing in them
    /// comes from the broker.
    /// </summary>
    public static void DeleteProfile(SecurityIdentifier account)
    {
        // Windows lets go of it only some time after the service has stopped. What stays is an empty profile.
        var waiting = Stopwatch.StartNew();
        while (DeleteProfileW(account.Value, null, null) == 0
            && Marshal.GetLastPInvokeError() != 2 // ERROR_FILE_NOT_FOUND
            && waiting.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(TimeSpan.FromMilliseconds(250));
        }
    }

    private static string? AskSession(int question)
    {
        const uint ownSession = uint.MaxValue; // WTS_CURRENT_SESSION
        if (WTSQuerySessionInformationW(0, ownSession, question, out var answer, out _) == 0)
        {
            return null;
        }

        try
        {
            return new string(answer);
        }
        finally
        {
            WTSFreeMemory(answer);
        }
    }

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int LookupAccountNameW(
        string? machine, string name, byte* identifier, ref uint identifierLength, char* domain, ref uint domainLength, out int kind);

    [LibraryImport("wtsapi32", SetLastError = true)]
    private static partial int WTSQuerySessionInformationW(
        nint server, uint session, int question, out char* answer, out uint length);

    [LibraryImport("wtsapi32")]
    private static partial void WTSFreeMemory(void* memory);

    [LibraryImport("userenv", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DeleteProfileW(string account, string? path, string? machine);
}
