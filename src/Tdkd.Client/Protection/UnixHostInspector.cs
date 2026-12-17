using Tdkd.Client.Platform;

namespace Tdkd.Client.Protection;

internal sealed class UnixHostInspector(IUnixSystem system) : IHostInspector
{
    private const string KernelRelease = "/proc/sys/kernel/osrelease";
    private const string InteropHandler = "/proc/sys/fs/binfmt_misc/WSLInterop";
    private const string WslSettings = "/etc/wsl.conf";

    public HostFacts Inspect() => new()
    {
        IsRoot = system.UserId == 0,
        Groups = system.ReadAccounts().GroupsOf(system.UserId, system.GroupIds),
        HasWslInterop = IsWsl() && IsInteropOn(),
    };

    private bool IsWsl() =>
        system.ReadFile(InteropHandler) is not null
        || system.ReadFile(KernelRelease)?.Contains("microsoft", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// A registered handler shows that interop works now, whatever the settings say, because they apply only after a restart
    /// of WSL. A missing handler proves nothing, since WSL's own init can start Windows programs without it. So interop
    /// counts as off only when the settings turn it off and the handler is gone.
    /// </summary>
    private bool IsInteropOn() =>
        system.ReadFile(InteropHandler)?.StartsWith("enabled", StringComparison.Ordinal) == true
        || !IsInteropTurnedOff(system.ReadFile(WslSettings) ?? "");

    private static bool IsInteropTurnedOff(string settings)
    {
        var section = "";
        var isOff = false;
        foreach (var line in settings.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('['))
            {
                section = line.Trim('[', ']', ' ');
            }
            else if (section.Equals("interop", StringComparison.OrdinalIgnoreCase)
                && line.Split('=', 2, StringSplitOptions.TrimEntries) is [var key, var value]
                && key.Equals("enabled", StringComparison.OrdinalIgnoreCase))
            {
                isOff = value.Equals("false", StringComparison.OrdinalIgnoreCase);
            }
        }

        return isOff;
    }
}
