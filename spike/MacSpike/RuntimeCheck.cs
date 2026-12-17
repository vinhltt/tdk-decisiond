using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Tdkd.Broker.Daemon;

namespace MacSpike;

/// <summary>Uses everything the daemon needs from the runtime and the system, to show what still works after a fork.</summary>
internal static class RuntimeCheck
{
    private static readonly Uri Public = new("https://api.github.com/");

    public static async Task<int> RunAsync(IReadOnlyDictionary<string, string> options)
    {
        var failed = new List<string>();
        var times = new StringBuilder();
        var details = new StringBuilder();

        async Task StepAsync(string name, Func<Task> step)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                await step().WaitAsync(TimeSpan.FromSeconds(20));
                times.Append($" {name}={watch.ElapsedMilliseconds}ms");
            }
            catch (Exception exception)
            {
                failed.Add($"{name}: {exception.GetType().Name}: {exception.Message.ReplaceLineEndings(" ")}");
            }
        }

        await StepAsync("random", () =>
        {
            Require(!RandomNumberGenerator.GetBytes(32).SequenceEqual(RandomNumberGenerator.GetBytes(32)));
            return Task.CompletedTask;
        });
        await StepAsync("crypto", Crypto);
        await StepAsync("threads", Threads);
        await StepAsync("signal", SignalAsync);
        await StepAsync("child", ChildAsync);
        await StepAsync("socket", () => KestrelAsync(options["--socket"]));
        if (!options.ContainsKey("--offline"))
        {
            await StepAsync("dns", async () => Require((await Dns.GetHostAddressesAsync(Public.Host)).Length > 0));
            await StepAsync("tls", async () => details.Append($" protocol={await TlsAsync(SystemTrustRoots.Load())}"));
            await StepAsync("tls-foreign-root", RefuseForeignRootAsync);
        }

        Console.WriteLine($"{(failed.Count == 0 ? "ALL-OK" : "FAILED")} {Early.Describe()}{details}{times} {string.Join(" | ", failed)}");
        Console.Out.Flush();
        if (failed.Count > 0)
        {
            return 1;
        }

        Early.Ready();
        return 0;
    }

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("unexpected result");
        }
    }

    private static Task Crypto()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = new byte[12], text = [1, 2, 3], sealedText = new byte[3], tag = new byte[16], opened = new byte[3];
        using (var cipher = new ChaCha20Poly1305(key))
        {
            cipher.Encrypt(nonce, text, sealedText, tag);
            cipher.Decrypt(nonce, sealedText, tag, opened);
        }

        Require(opened.SequenceEqual(text));
        Require(HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32).Length == 32);
        using var pair = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Require(pair.VerifyData(text, pair.SignData(text, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256));
        return Task.CompletedTask;
    }

    private static async Task Threads()
    {
        var total = 0;
        await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() =>
        {
            GC.KeepAlive(new byte[200_000]);
            Thread.Sleep(5);
            Interlocked.Increment(ref total);
        })));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Require(total == 64);
    }

    private static async Task SignalAsync()
    {
        var received = new TaskCompletionSource();
        using var registration = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            received.TrySetResult();
        });
        using (Process.Start("/bin/kill", ["-TERM", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
        {
            await received.Task;
        }
    }

    private static async Task ChildAsync()
    {
        using var child = Process.Start(new ProcessStartInfo("/usr/bin/true"))!;
        await child.WaitForExitAsync();
        Require(child.ExitCode == 0);
    }

    /// <summary>The way the product serves: bind with BrokerSocket, hand the descriptor to Kestrel, ask who connected.</summary>
    private static async Task KestrelAsync(string path)
    {
        var bound = BrokerSocket.Bind(path);
        SocketPeer? seen = null;
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
            options.ListenHandle((ulong)bound.SafeHandle.DangerousGetHandle(), listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.Use(next => connection =>
                {
                    seen = SocketPeer.Of(connection.Features.Get<IConnectionSocketFeature>()!.Socket);
                    return next(connection);
                });
            }));
        await using var server = builder.Build();
        server.Run(context => context.Response.WriteAsync("sample"));
        await server.StartAsync();
        bound.SafeHandle.SetHandleAsInvalid();

        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, cancellation) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellation);
                return new NetworkStream(socket, ownsSocket: true);
            },
        });
        Require(await client.GetStringAsync("http://broker/") == "sample");
        Require(seen?.ProcessId == Environment.ProcessId);
        Require(BrokerSocket.BelongsToThisProcess(path));
        await server.StopAsync();
        File.Delete(path);
    }

    private static async Task<string> TlsAsync(X509Certificate2Collection roots)
    {
        var protocol = "?";
        var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        policy.CustomTrustStore.AddRange(roots);
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy },
            PlaintextStreamFilter = (context, _) =>
            {
                protocol = (context.PlaintextStream as SslStream)?.SslProtocol.ToString() ?? "?";
                return ValueTask.FromResult(context.PlaintextStream);
            },
        };
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, Public);
        request.Headers.UserAgent.ParseAdd("sample");
        using var response = await client.SendAsync(request);
        return protocol;
    }

    private static async Task RefuseForeignRootAsync()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=sample authority", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        try
        {
            await TlsAsync([authority]);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            return;
        }

        throw new InvalidOperationException("the server was accepted although its authority is unknown");
    }
}
