using System.Runtime.Versioning;
using System.Security.Principal;

namespace Tdkd.Client.Protection;

[SupportedOSPlatform("windows")]
internal sealed class WindowsHostInspector : IHostInspector
{
    public HostFacts Inspect()
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value;
        using var identity = WindowsIdentity.GetCurrent();

        // Without elevation the group is in the token only to deny access. The claims list it in both cases, while a role
        // check would call such an administrator a standard user.
        return new HostFacts
        {
            IsWindowsAdministrator = identity.Claims.Any(claim => claim.Value == administrators),
        };
    }
}
