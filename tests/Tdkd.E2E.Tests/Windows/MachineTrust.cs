using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Tdkd.E2E.Tests.Support;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>Makes every program of the machine trust an authority until it is disposed of, as an administrator can.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MachineTrust : IDisposable
{
    private readonly X509Certificate2 _authority;

    public MachineTrust(string certificatePem)
    {
        _authority = X509Certificate2.CreateFromPem(certificatePem);
        Change(store => store.Add(_authority));
    }

    /// <summary>It changes what the whole machine trusts, which is acceptable only on a machine that is thrown away afterwards.</summary>
    public static void Require()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
            "Changes the certificates of the machine, so it runs only on a CI runner");
        Requirements.Need(Environment.IsPrivilegedProcess, "Needs an administrator");
    }

    public void Dispose()
    {
        Change(store => store.Remove(_authority));
        _authority.Dispose();
    }

    private static void Change(Action<X509Store> change)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        change(store);
    }
}
