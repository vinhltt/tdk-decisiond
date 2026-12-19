using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Protection;

/// <summary>Words the real protection of the keys on this machine, including what weakens it.</summary>
internal static class ProtectionReport
{
    // Members can start a privileged container that has the whole disk and every process of the host.
    private static readonly string[] RootGroups = ["docker", "lxd"];

    private static readonly string[] SudoGroups = ["sudo", "wheel", "admin"];

    /// <param name="level">Null while no broker runs.</param>
    public static string Describe(ProtectionLevel? level) => level switch
    {
        ProtectionLevel.L1 => "L1, the broker runs as your own user",
        ProtectionLevel.L2 => "L2, the broker runs as a service under its own account",
        _ => "none active, because no broker runs",
    };

    public static IReadOnlyList<string> Warnings(ProtectionLevel? level, OsFamily os, HostFacts facts)
    {
        var warnings = new List<string>();
        if (facts.IsRoot)
        {
            warnings.Add("this session runs as root, so neither L1 nor L2 keeps the keys from it");
        }

        if (facts.Groups.Intersect(RootGroups).ToList() is { Count: > 0 } rootGroups)
        {
            warnings.Add(
                $"this user is in {GroupList(rootGroups)}, which gives root access without a password. Root can read the "
                + "memory of the broker, so L2 is not effective on this machine");
        }

        if (facts.Groups.Intersect(SudoGroups).ToList() is { Count: > 0 } sudoGroups)
        {
            warnings.Add(
                $"this user can use sudo through {GroupList(sudoGroups)}, so L2 is effective only while sudo asks for a password");
        }

        if (facts.HasWslInterop)
        {
            warnings.Add(
                "Windows interop is on in this WSL system, which gives root access without a password: L1 stops only "
                + "accidental leaks, and L2 is not supported until /etc/wsl.conf turns interop off");
        }

        if (os == OsFamily.Windows && level == ProtectionLevel.L1)
        {
            warnings.Add(
                "programs of this user cannot simply read the broker's memory, but L1 is no boundary against a program that "
                + "targets the broker");
        }

        if (os == OsFamily.MacOS && level == ProtectionLevel.L1)
        {
            warnings.Add(
                "on macOS a program of this user that is allowed to debug others may be able to read the broker's memory, so L1 "
                + "is no boundary against a program that targets the broker");
        }

        if (facts.IsWindowsAdministrator == true)
        {
            warnings.Add(
                "this account is an administrator, so L2 only makes access to the keys harder; it is a boundary for a "
                + "standard account");
        }

        return warnings;
    }

    private static string GroupList(List<string> names) =>
        (names.Count == 1 ? "the group " : "the groups ") + string.Join(" and ", names);
}
