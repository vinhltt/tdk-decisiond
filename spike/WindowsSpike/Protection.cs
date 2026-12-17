using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace WindowsSpike;

/// <summary>Access lists for the process that holds keys, and what a process can find out about an account.</summary>
internal static unsafe class Protection
{
    /// <summary>Wait for it, see that it exists, end it.</summary>
    private const string Harmless = "0x101001";

    private static string User => WindowsIdentity.GetCurrent().User!.Value;

    /// <summary>The user loses the rights that lead to the memory. The owner can still rewrite the list.</summary>
    public static string WithoutMemoryAccess => $"D:P(A;;GA;;;SY)(A;;{Harmless};;;{User})";

    /// <summary>The same, and an entry for OWNER RIGHTS, which replaces what an owner may do without being listed.</summary>
    public static string WithoutOwnerRights => $"D:P(A;;GA;;;SY)(A;;{Harmless};;;{User})(A;;{Harmless};;;OW)";

    /// <summary>For threads and every other object that is created without a list of its own.</summary>
    public static string ForNewObjects => $"D:P(A;;GA;;;SY)(A;;0x100000;;;{User})(A;;0x100000;;;OW)";

    public static byte[] Parse(string sddl)
    {
        var descriptor = new RawSecurityDescriptor(sddl);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return bytes;
    }

    public static void Apply(nint handle, string sddl)
    {
        fixed (byte* descriptor = Parse(sddl))
        {
            Check(Native.SetKernelObjectSecurity(handle, Native.DaclInformation, descriptor));
        }
    }

    /// <summary>Threads that start later, also in child processes, get this list from the token.</summary>
    public static void SetDefaultList(string sddl)
    {
        const uint adjustDefault = 0x80;
        Check(Native.OpenProcessToken(Native.GetCurrentProcess(), adjustDefault, out var token));
        try
        {
            SetDefaultList(token, sddl);
        }
        finally
        {
            _ = Native.CloseHandle(token);
        }
    }

    /// <summary>
    /// For a process that has not run yet: every thread it starts later is closed to the user, and nobody can change that
    /// through its token. When the creator has a strict default list itself, the token of the child gets that list as its own
    /// protection, and then the child cannot even ask who it is.
    /// </summary>
    public static void ProtectToken(nint process)
    {
        const uint adjustDefaultAndWriteDac = 0x40080;
        const string readOnly = "0x20008"; // READ_CONTROL, TOKEN_QUERY
        Check(Native.OpenProcessToken(process, adjustDefaultAndWriteDac, out var token));
        try
        {
            SetDefaultList(token, ForNewObjects);
            Apply(token, $"D:P(A;;GA;;;SY)(A;;{readOnly};;;{User})(A;;{readOnly};;;OW)");
        }
        finally
        {
            _ = Native.CloseHandle(token);
        }
    }

    private static void SetDefaultList(nint token, string sddl)
    {
        const int defaultDacl = 6; // TokenDefaultDacl
        var list = new RawSecurityDescriptor(sddl).DiscretionaryAcl!;
        var bytes = new byte[list.BinaryLength];
        list.GetBinaryForm(bytes, 0);
        fixed (byte* pointer = bytes)
        {
            var information = (nint)pointer;
            Check(Native.SetTokenInformation(token, defaultDacl, &information, (uint)sizeof(nint)));
        }
    }

    public static string SetDebugPrivilege(bool isEnabled)
    {
        const uint adjustAndQuery = 0x28;
        Check(Native.OpenProcessToken(Native.GetCurrentProcess(), adjustAndQuery, out var token));
        try
        {
            Check(Native.LookupPrivilegeValueW(null, "SeDebugPrivilege", out var luid));
            var privilege = new Native.TokenPrivilege { Count = 1, Luid = luid, Attributes = isEnabled ? 2u : 0 };
            Check(Native.AdjustTokenPrivileges(token, 0, &privilege, 0, 0, 0));
            return Marshal.GetLastPInvokeError() == 0 ? (isEnabled ? "enabled" : "disabled") : "not held";
        }
        finally
        {
            _ = Native.CloseHandle(token);
        }
    }

    /// <summary>The account a process runs as, asked through its token.</summary>
    public static string AccountOfProcess(uint processId)
    {
        const uint query = 0x8;
        var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, 0, processId);
        if (process == 0)
        {
            return $"OpenProcess: {Native.Outcome(false)}";
        }

        try
        {
            if (Native.OpenProcessToken(process, query, out var token) == 0)
            {
                return $"OpenProcessToken: {Native.Outcome(false)}";
            }

            using var identity = new WindowsIdentity(token);
            _ = Native.CloseHandle(token);
            return $"{identity.User} ({identity.Name})";
        }
        finally
        {
            _ = Native.CloseHandle(process);
        }
    }

    /// <summary>The SID of a service account follows from the name of the service alone.</summary>
    public static SecurityIdentifier ServiceSid(string serviceName)
    {
        var hash = SHA1.HashData(Encoding.Unicode.GetBytes(serviceName.ToUpperInvariant()));
        var parts = Enumerable.Range(0, 5).Select(index => BitConverter.ToUInt32(hash, index * 4));
        return new SecurityIdentifier("S-1-5-80-" + string.Join('-', parts));
    }

    public static void Describe(Report report)
    {
        using var identity = WindowsIdentity.GetCurrent();
        report.Add("user", $"{identity.User} ({identity.Name})");
        report.Add("token.owner", identity.Owner);
        var groups = identity.Claims.Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal);
        report.Add("token.has-administrators", groups.Contains("S-1-5-32-544"));
        report.Add("token.is-elevated-administrator", new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
        report.Add("token.integrity", identity.Claims.FirstOrDefault(claim => claim.Value.StartsWith("S-1-16-", StringComparison.Ordinal))?.Value ?? "not listed");
        report.Add("token.interactive", groups.Contains("S-1-5-4"));
        report.Add("token.batch", groups.Contains("S-1-5-3"));
        report.Add("token.service", groups.Contains("S-1-5-6"));
        report.Add("session", System.Diagnostics.Process.GetCurrentProcess().SessionId);
        report.Add("profile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        report.Add("localappdata", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        report.Add("console", Terminal.Describe());
    }

    public static void Check(int result)
    {
        if (result == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }
}
