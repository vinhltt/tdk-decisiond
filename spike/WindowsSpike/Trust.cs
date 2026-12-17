using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace WindowsSpike;

/// <summary>Which certificate authorities the broker may trust on Windows, where they are no file but a store.</summary>
internal static class Trust
{
    private static readonly string[] Hosts =
    [
        "openrouter.ai", "api.openai.com", "api.typesafe.ai", "generativelanguage.googleapis.com", "ai-gateway.vercel.sh",
        "api.cloudflare.com",
    ];

    private static X509Certificate2Collection Read(StoreName name, StoreLocation location)
    {
        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        return store.Certificates;
    }

    /// <summary>The way of the Linux broker: a list of roots that this code loaded itself.</summary>
    private static string CheckWithList(X509Certificate2 leaf, X509Certificate2Collection sent, X509Certificate2Collection roots)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        return Build(chain, leaf, sent);
    }

    /// <summary>The trust of the machine, without what the current user added.</summary>
    private static string CheckWithMachine(X509Certificate2 leaf, X509Certificate2Collection sent)
    {
        using var chain = new X509Chain(useMachineContext: true);
        return Build(chain, leaf, sent);
    }

    private static string CheckWithUser(X509Certificate2 leaf, X509Certificate2Collection sent)
    {
        using var chain = new X509Chain();
        return Build(chain, leaf, sent);
    }

    private static string Build(X509Chain chain, X509Certificate2 leaf, X509Certificate2Collection sent)
    {
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ExtraStore.AddRange(sent);
        var isValid = chain.Build(leaf);
        return isValid ? "trusted" : "REJECTED " + string.Join(',', chain.ChainStatus.Select(status => status.Status));
    }

    private static async Task<(X509Certificate2 Leaf, X509Certificate2Collection Sent, SslPolicyErrors Errors)> FetchAsync(
        Func<TcpClient, Task> connect, string host)
    {
        X509Certificate2? leaf = null;
        var sent = new X509Certificate2Collection();
        var errors = SslPolicyErrors.None;
        using var client = new TcpClient();
        await connect(client);
        await using var stream = new SslStream(client.GetStream(), false, (_, certificate, chain, problems) =>
        {
            leaf = new X509Certificate2(certificate!);
            foreach (var element in chain!.ChainElements)
            {
                sent.Add(new X509Certificate2(element.Certificate));
            }

            errors = problems;
            return true;
        });
        await stream.AuthenticateAsClientAsync(host);
        return (leaf!, sent, errors);
    }

    public static async Task<int> HostsAsync(Arguments arguments, Report report)
    {
        foreach (var (name, location) in new[]
        {
            (StoreName.Root, StoreLocation.LocalMachine), (StoreName.AuthRoot, StoreLocation.LocalMachine),
            (StoreName.Root, StoreLocation.CurrentUser),
        })
        {
            report.Try($"roots.{location}.{name}", () => Read(name, location).Count);
        }

        var used = new Dictionary<string, X509Certificate2>();
        foreach (var host in Hosts)
        {
            try
            {
                var (leaf, sent, _) = await FetchAsync(client => client.ConnectAsync(host, 443), host);
                var root = sent[^1];
                used[root.Thumbprint] = root;

                // Only what the server sent: the root that this process happened to find must not help the other checks.
                var intermediates = new X509Certificate2Collection(
                    sent.Where(certificate => certificate.Subject != certificate.Issuer).ToArray());
                var list = CheckWithList(leaf, intermediates, Read(StoreName.Root, StoreLocation.LocalMachine));
                report.Add($"roots.{host}", $"own list {list}; machine {CheckWithMachine(leaf, intermediates)}; root {root.GetNameInfo(X509NameType.SimpleName, false)}");
            }
            catch (Exception exception)
            {
                report.Add($"roots.{host}", $"{exception.GetType().Name}: {exception.Message}");
            }
        }

        if (arguments.Has("without-used"))
        {
            CheckWithout(used.Values, arguments, report);
        }

        return 0;
    }

    /// <summary>
    /// A machine that was installed a moment ago has only a few roots, and the system fetches the others when it needs them.
    /// This takes the used roots away, looks again from a new process, and puts them back, because the runner needs them too.
    /// </summary>
    private static void CheckWithout(IEnumerable<X509Certificate2> used, Arguments arguments, Report report)
    {
        var removed = new List<(StoreName Store, X509Certificate2Collection Roots)>();
        try
        {
            foreach (var name in (StoreName[])[StoreName.Root, StoreName.AuthRoot])
            {
                using var store = new X509Store(name, StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadWrite);
                foreach (var root in used)
                {
                    var found = store.Certificates.Find(X509FindType.FindByThumbprint, root.Thumbprint, validOnly: false);
                    if (found.Count > 0)
                    {
                        removed.Add((name, found));
                        store.RemoveRange(found);
                        report.Add($"roots.removed.{name}", root.GetNameInfo(X509NameType.SimpleName, false));
                    }
                }
            }

            for (var pass = 1; pass <= 2; pass++)
            {
                report.Add("===== without the used roots, pass", pass);
                var child = Spawner.Start(
                    $"\"{Environment.ProcessPath}\" roots --out {arguments.Require("out")}", new SpawnOptions { Flags = Native.CreateNoWindow });
                report.Add("exit of the check", Spawner.WaitForExit(child.Process, 60_000));
            }
        }
        finally
        {
            foreach (var (name, roots) in removed)
            {
                using var store = new X509Store(name, StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadWrite);
                store.AddRange(roots);
            }

            report.Add("roots.restored", removed.Count);
        }
    }

    /// <summary>Adds an authority the way a program of the user can do it without a question to the user.</summary>
    public static async Task<int> PlantAsync(Arguments arguments, Report report)
    {
        using var authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var authorityRequest = new CertificateRequest("CN=Spike Sample Authority", authorityKey, HashAlgorithmName.SHA256);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = authorityRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var signed = request.Create(authority, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(12), [1, 2, 3, 4]);
        using var withKey = signed.CopyWithPrivateKey(key);
        using var certificate = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);

        using var publicOnly = X509CertificateLoader.LoadCertificate(authority.Export(X509ContentType.Cert));
        var how = arguments.Require("how");
        var location = how == "machine" ? StoreLocation.LocalMachine : StoreLocation.CurrentUser;
        report.Try($"plant.{how}", () => Plant(publicOnly, how, location));

        // Before the process builds any other chain, so that nothing it remembers can help.
        report.Add("plant.first.own-list-of-machine-roots", CheckWithList(signed, [], Read(StoreName.Root, StoreLocation.LocalMachine)));
        report.Add("plant.first.machine-context", CheckWithMachine(signed, []));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepting = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await using var stream = new SslStream(socket.GetStream());
            await stream.AuthenticateAsServerAsync(certificate);
        });
        var (leaf, _, errors) = await FetchAsync(
            client => client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port), "localhost");
        await accepting;
        report.Add("plant.default-client", errors);
        report.Add("plant.current-user-context", CheckWithUser(leaf, []));
        report.Add("plant.machine-context", CheckWithMachine(leaf, []));
        report.Add("plant.own-list-of-machine-roots", CheckWithList(leaf, [], Read(StoreName.Root, StoreLocation.LocalMachine)));
        report.Add("plant.root-visible-in-machine-store", Read(StoreName.Root, StoreLocation.LocalMachine).Any(root => root.Thumbprint == publicOnly.Thumbprint));
        Registry.CurrentUser.DeleteSubKey($@"{Stores}\Root\Certificates\{publicOnly.Thumbprint}", throwOnMissingSubKey: false);
        if (how == "machine")
        {
            using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            store.Remove(publicOnly);
        }

        return 0;
    }

    private const string Stores = @"Software\Microsoft\SystemCertificates";

    private static string Plant(X509Certificate2 authority, string how, StoreLocation location)
    {
        if (how != "registry")
        {
            using var answer = how == "answered-dialog" ? new Timer(_ => AnswerOwnDialogs(), null, 500, 500) : null;
            var adding = Task.Run(() =>
            {
                using var store = new X509Store(StoreName.Root, location);
                store.Open(OpenFlags.ReadWrite);
                store.Add(authority);
            });
            return adding.Wait(20_000) ? $"ok, dialogs answered by the program itself: {s_answered}" : "still waiting for an answer of the user after 20 s";
        }

        using (var mine = new X509Store(StoreName.TrustedPeople, StoreLocation.CurrentUser))
        {
            mine.Open(OpenFlags.ReadWrite);
            mine.Add(authority);
        }

        using var source = Registry.CurrentUser.OpenSubKey($@"{Stores}\TrustedPeople\Certificates\{authority.Thumbprint}");
        using var target = Registry.CurrentUser.CreateSubKey($@"{Stores}\Root\Certificates\{authority.Thumbprint}");
        target.SetValue("Blob", source!.GetValue("Blob")!, RegistryValueKind.Binary);
        return "ok, without a question to the user";
    }

    private static int s_answered;

    private static unsafe void AnswerOwnDialogs() => _ = Native.EnumWindows(&Answer, 0);

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static unsafe int Answer(nint window, nint parameter)
    {
        const uint command = 0x111; // WM_COMMAND
        const int yes = 6; // IDYES
        _ = Native.GetWindowThreadProcessId(window, out var owner);
        if (owner == Environment.ProcessId && Native.IsWindowVisible(window) != 0)
        {
            s_answered++;
            _ = Native.PostMessageW(window, command, yes, 0);
        }

        return 1;
    }
}
