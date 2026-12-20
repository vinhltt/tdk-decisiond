using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Transport;

/// <summary>A broker that speaks the protocol, records every request and holds no key.</summary>
internal sealed class FakeBroker : IAsyncDisposable
{
    private readonly WebApplication _server;
    private readonly ConcurrentQueue<RecordedRequest> _requests = new();

    private FakeBroker(WebApplication server) => _server = server;

    public BrokerStatus Status { get; set; } = StatusWith(ProfileWith("sample-dev", Binding(ProviderNames.OpenRouter)));

    /// <summary>Value of the protocol header in every response; null leaves the header out.</summary>
    public string? ProtocolVersion { get; set; } = BrokerProtocol.Version;

    /// <summary>Answers a forwarded call. Null ends the connection without an answer.</summary>
    public Func<RecordedRequest, FakeResponse?> Forward { get; set; } = _ => Noul(0.9);

    /// <summary>Accepts every connection and answers none, like a broker that was stopped in the middle of its work.</summary>
    public bool IsFrozen { get; set; }

    /// <summary>
    /// Ends every connection without an answer, also one that asks for the status, like a broker whose keys are wiped and that
    /// is about to end.
    /// </summary>
    public bool IsStopping { get; set; }

    public IReadOnlyList<RecordedRequest> Requests => [.. _requests];

    public IReadOnlyList<RecordedRequest> Forwarded =>
        [.. _requests.Where(request => request.Target == BrokerProtocol.ForwardPath)];

    /// <param name="location">Path of the socket, or name of the pipe on Windows.</param>
    public static async Task<FakeBroker> StartAsync(string location)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        if (OperatingSystem.IsWindows())
        {
            ListenOnPipe(builder, location);
        }
        else
        {
            File.Delete(location);
            builder.WebHost.ConfigureKestrel(options => options.ListenUnixSocket(location));
        }

        var broker = new FakeBroker(builder.Build());
        broker._server.Run(broker.HandleAsync);
        await broker._server.StartAsync();
        return broker;
    }

    /// <summary>An upstream response of a System One provider to a yes or no question.</summary>
    public static FakeResponse Noul(double probability) => new(200, JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["model"] = "sample-model-1",
        ["answers"] = new { answer = new { type = "noul", noul = probability } },
        ["usage"] = new { input_tokens = 12, output_tokens = 3 },
    }));

    /// <summary>An error that the broker produced itself.</summary>
    public static FakeResponse Error(string code, string message = "sample message") =>
        new(BrokerErrorCodes.Find(code)?.HttpStatus ?? 400, JsonSerializer.Serialize(
            new BrokerError { Code = code, Message = message }, ContractsJsonContext.Default.BrokerError))
        {
            Headers = new Dictionary<string, string> { [BrokerProtocol.ErrorHeader] = code },
        };

    public static BrokerStatus StatusWith(params UnlockedProfile[] profiles) => new()
    {
        Version = "1.2.3",
        Protection = ProtectionLevel.L1,
        Profiles = profiles,
    };

    public static UnlockedProfile ProfileWith(string name, params BindingStatus[] bindings) => new()
    {
        Name = name,
        DefaultBinding = bindings.FirstOrDefault()?.Name,
        Bindings = bindings,
    };

    public static BindingStatus Binding(string name, WireFormat format = WireFormat.SystemOne) => new()
    {
        Name = name,
        Kind = ProviderNames.IsBuiltIn(name) ? BindingKind.Provider : BindingKind.Endpoint,
        Origin = "https://upstream.example",
        Format = format,
        KeySource = KeySourceKind.LocalVault,
        Budget = new BudgetStatus { Day = new DateOnly(2026, 1, 1), RequestsUsed = 3, RequestsLimit = 200, InputTokensUsed = 900 },
    };

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [SupportedOSPlatform("windows")]
    private static void ListenOnPipe(WebApplicationBuilder builder, string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();

        // Without this, the pipe of an administrator belongs to the group of all administrators.
        security.SetOwner(identity.User!);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        builder.WebHost.UseNamedPipes(options =>
        {
            options.CurrentUserOnly = false;
            options.PipeSecurity = security;
        });
        builder.WebHost.ConfigureKestrel(options => options.ListenNamedPipe(name));
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted);
        var request = new RecordedRequest(
            context.Request.Method,
            context.Request.Path,
            context.Request.Headers.ToDictionary(
                header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            body.ToArray());
        _requests.Enqueue(request);
        if (IsFrozen)
        {
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        }

        var response = request.Target switch
        {
            _ when IsStopping => null,
            BrokerProtocol.StatusPath => new FakeResponse(
                200, JsonSerializer.Serialize(Status, ContractsJsonContext.Default.BrokerStatus)),
            BrokerProtocol.ForwardPath => Forward(request),
            _ => new FakeResponse(404, "{}"),
        };
        if (response is null)
        {
            context.Abort();
            return;
        }

        context.Response.StatusCode = response.Status;
        context.Response.ContentType = "application/json";
        if (ProtocolVersion is not null)
        {
            context.Response.Headers[BrokerProtocol.VersionHeader] = ProtocolVersion;
        }

        foreach (var (name, value) in response.Headers)
        {
            context.Response.Headers[name] = value;
        }

        await context.Response.WriteAsync(response.Body, context.RequestAborted);
    }
}
