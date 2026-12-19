using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>Who may do what with the process that holds keys, its threads and its token.</summary>
/// <remarks>
/// Every list has an entry for OWNER RIGHTS. Without one, the owner of an object may always rewrite its list, and the owner
/// is the user whose other programs the list is about. What is not listed is refused, and the local system keeps everything.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static unsafe class AccessList
{
    private const int SeeWaitAndEnd = 0x101001; // SYNCHRONIZE, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_TERMINATE
    private const int Wait = 0x100000; // SYNCHRONIZE
    private const int Identify = 0x20008; // READ_CONTROL, TOKEN_QUERY

    private const uint ChangeToken = 0x40080; // WRITE_DAC, TOKEN_ADJUST_DEFAULT
    private const int DefaultListOfToken = 6; // TokenDefaultDacl
    private const int ListInformation = 4; // DACL_SECURITY_INFORMATION

    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier OwnerRights = new("S-1-3-4");

    public static byte[] ForProcess { get; } = Create(SeeWaitAndEnd);

    /// <summary>For threads, and for every object that is created without a list of its own.</summary>
    public static byte[] ForThread { get; } = Create(Wait);

    private static byte[] ForToken { get; } = Create(Identify);

    public static void Apply(nint handle, byte[] descriptor)
    {
        fixed (byte* content = descriptor)
        {
            SystemCalls.Require(SystemCalls.SetKernelObjectSecurity(handle, ListInformation, content));
        }
    }

    /// <summary>
    /// For a process that has not run yet: every thread it starts later is closed to other programs, and none of them can
    /// change that through its token.
    /// </summary>
    /// <remarks>
    /// The creator cannot set its own default list instead. The token of the new process would get that list as its own
    /// protection, and the process could not even ask who it is.
    /// </remarks>
    public static void ApplyToTokenOf(nint process)
    {
        SystemCalls.Require(SystemCalls.OpenProcessToken(process, ChangeToken, out var token));
        using (token)
        {
            var list = new RawSecurityDescriptor(ForThread, 0).DiscretionaryAcl!;
            var content = new byte[list.BinaryLength];
            list.GetBinaryForm(content, 0);
            fixed (byte* pointer = content)
            {
                var information = pointer;
                SystemCalls.Require(
                    SystemCalls.SetTokenInformation(token, DefaultListOfToken, &information, (uint)sizeof(byte*)));
            }

            Apply(token.DangerousGetHandle(), ForToken);
        }
    }

    /// <summary>Asks the system for the list of this process.</summary>
    public static bool ProtectsThisProcess() =>
        GrantsOnly(Read(SystemCalls.GetCurrentProcess()), SeeWaitAndEnd);

    /// <summary>Asks the system what protects the threads of this process and its token.</summary>
    public static bool ProtectsThisToken()
    {
        const uint query = 0x20008; // READ_CONTROL, TOKEN_QUERY
        SystemCalls.Require(SystemCalls.OpenProcessToken(SystemCalls.GetCurrentProcess(), query, out var token));
        using (token)
        {
            return GrantsOnly(Read(token.DangerousGetHandle()), Identify) && GrantsOnly(ReadDefaultList(token), Wait);
        }
    }

    /// <summary>True when the list gives nobody but the local system more than <paramref name="rights"/>.</summary>
    internal static bool GrantsOnly(RawAcl? list, int rights)
    {
        // An object without a list is open to everybody.
        var limitsOwner = false;
        foreach (var entry in list ?? new RawAcl(GenericAcl.AclRevision, 0))
        {
            if (entry is not CommonAce common)
            {
                return false;
            }

            if (common.AceQualifier != AceQualifier.AccessAllowed || common.SecurityIdentifier == LocalSystem)
            {
                continue;
            }

            if (common.SecurityIdentifier != OwnerRights || (common.AccessMask & ~rights) != 0)
            {
                return false;
            }

            limitsOwner = true;
        }

        return limitsOwner;
    }

    private static byte[] Create(int rightsOfOwner)
    {
        const int everything = 0x10000000; // GENERIC_ALL
        var list = new RawAcl(GenericAcl.AclRevision, 2);
        list.InsertAce(0, Allow(everything, LocalSystem));
        list.InsertAce(1, Allow(rightsOfOwner, OwnerRights));
        var descriptor = new RawSecurityDescriptor(
            ControlFlags.DiscretionaryAclPresent | ControlFlags.DiscretionaryAclProtected | ControlFlags.SelfRelative,
            owner: null, group: null, systemAcl: null, list);
        var content = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(content, 0);
        return content;
    }

    private static CommonAce Allow(int rights, SecurityIdentifier account) =>
        new(AceFlags.None, AceQualifier.AccessAllowed, rights, account, isCallback: false, opaque: null);

    private static RawAcl? Read(nint handle)
    {
        _ = SystemCalls.GetKernelObjectSecurity(handle, ListInformation, null, 0, out var size);
        var content = new byte[size];
        fixed (byte* pointer = content)
        {
            SystemCalls.Require(SystemCalls.GetKernelObjectSecurity(handle, ListInformation, pointer, size, out _));
        }

        return new RawSecurityDescriptor(content, 0).DiscretionaryAcl;
    }

    private static RawAcl? ReadDefaultList(SafeAccessTokenHandle token)
    {
        _ = SystemCalls.GetTokenInformation(token, DefaultListOfToken, null, 0, out var size);
        if (size == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var content = new byte[size];
        fixed (byte* pointer = content)
        {
            SystemCalls.Require(SystemCalls.GetTokenInformation(token, DefaultListOfToken, pointer, size, out _));

            // The result starts with the address of the list, which lies further back in the same buffer.
            var list = *(byte**)pointer;
            return list is null ? null : new RawAcl(content, (int)(list - pointer));
        }
    }
}
