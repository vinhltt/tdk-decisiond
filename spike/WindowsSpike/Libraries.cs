using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WindowsSpike;

/// <summary>Which libraries and settings get into the process from outside.</summary>
internal static class Libraries
{
    public static bool HasDiagnosticsPipe() =>
        Directory.GetFiles(@"\\.\pipe\").Any(name => name.Contains($"dotnet-diagnostic-{Environment.ProcessId}", StringComparison.Ordinal));

    /// <summary>Uses what the broker uses, and then lists the libraries that did not come from the system folder.</summary>
    public static async Task<int> WorkAsync(Arguments arguments, Report report)
    {
        const uint system32 = 0x800;
        if (arguments.Has("system-folder-only"))
        {
            report.Add("work.SetDefaultDllDirectories", Native.Outcome(Native.SetDefaultDllDirectories(system32) != 0));
        }

        if (arguments.Has("prefer-system-images"))
        {
            report.Add("work.SetProcessMitigationPolicy", Native.PreferSystemImages());
        }

        await using (var server = Pipes.Build("spike-work-" + Environment.ProcessId, Pipes.SecurityFor(null, true), new Report(null), "ok", null))
        {
            await server.StartAsync();
            report.Add("work.pipe", await Pipes.CallAsync(".", "spike-work-" + Environment.ProcessId, null));
            await server.StopAsync();
        }

        report.Try("work.tls", () => HandshakeAsync().GetAwaiter().GetResult());
        report.Try("work.chacha", () => ChaCha20Poly1305.IsSupported);
        report.Try("work.dpapi", () => Vaulting.Protect([1, 2, 3], forMachine: false).Length);
        report.Try("work.service-manager", () => ServiceHost.ProcessIdOf("Winmgmt"));
        report.Try("work.names", () => Dns.GetHostAddresses("localhost").Length);

        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(module => module.FileName).ToList();
        var foreign = modules.Where(path => !path.StartsWith(system, StringComparison.OrdinalIgnoreCase) && path != Environment.ProcessPath).ToList();
        report.Add("work.foreign-modules", foreign.Count == 0 ? "none" : string.Join(' ', foreign));
        report.Add("work.system-modules", string.Join(' ', modules.Where(path => path.StartsWith(system, StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName)));
        return 0;
    }

    private static async Task<string> HandshakeAsync()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepting = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await using var stream = new SslStream(socket.GetStream());
            await stream.AuthenticateAsServerAsync(certificate);
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        await using var tls = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync("localhost");
        await accepting;
        return tls.SslProtocol.ToString();
    }

    /// <summary>Shows the effect of variables that configure the runtime, proxies and key logging.</summary>
    public static async Task<int> SettingsAsync(Arguments arguments, Report report)
    {
        report.Add("settings.server-gc", GCSettings.IsServerGC);
        report.Add("settings.ipv6", Socket.OSSupportsIPv6);
        report.Add("settings.heap-limit", GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        report.Add("settings.diagnostics-pipe", HasDiagnosticsPipe());
        report.Try("settings.tls", () => HandshakeAsync().GetAwaiter().GetResult());
        if (arguments.Get("proxy-port") is { } port)
        {
            var connections = 0;
            using var proxy = new TcpListener(IPAddress.Loopback, int.Parse(port, System.Globalization.CultureInfo.InvariantCulture));
            proxy.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using var socket = await proxy.AcceptTcpClientAsync();
                    connections++;
                }
            });
            foreach (var useProxy in (bool[])[true, false])
            {
                connections = 0;
                using var client = new HttpClient(new SocketsHttpHandler { UseProxy = useProxy }) { Timeout = TimeSpan.FromSeconds(10) };
                string outcome;
                try
                {
                    using var response = await client.GetAsync(new Uri("http://proxied.invalid/"));
                    outcome = response.StatusCode.ToString();
                }
                catch (Exception exception)
                {
                    outcome = exception.GetType().Name;
                }

                report.Add($"settings.proxy.UseProxy={useProxy}", $"{connections} connections reached the proxy ({outcome})");
            }
        }

        return 0;
    }

    /// <summary>Crashes while holding a sentinel, to see what error reporting leaves on the disk.</summary>
    public static int Crash(Arguments arguments, Report report)
    {
        const uint noHeap = 1;
        const uint criticalErrors = 1;
        const uint faultBox = 2;
        var sentinel = Sentinel.Create();
        File.WriteAllBytes(arguments.Require("truth"), sentinel);
        Memory.Keep(sentinel);
        switch (arguments.Require("arm"))
        {
            case "no-heap":
                report.Add("crash.WerSetFlags", Native.WerSetFlags(noHeap));
                break;
            case "error-mode":
                _ = Native.SetErrorMode(criticalErrors | faultBox);
                break;
        }

        report.Add("crash.arm", arguments.Require("arm"));
        Environment.FailFast("sample crash");
        return 0;
    }

    /// <summary>Looks for a sentinel in every file of a folder.</summary>
    public static int Search(Arguments arguments, Report report)
    {
        var sentinel = File.ReadAllBytes(arguments.Require("truth"));
        var files = Directory.Exists(arguments.Require("folder"))
            ? Directory.GetFiles(arguments.Require("folder"), "*", SearchOption.AllDirectories) : [];
        report.Add("search.files", files.Length);
        foreach (var file in files)
        {
            report.Add("search." + Path.GetFileName(file), $"{new FileInfo(file).Length / 1024} KiB, {(Sentinel.IsInFile(file, sentinel) ? "SENTINEL FOUND" : "no sentinel")}");
        }

        return 0;
    }
}
