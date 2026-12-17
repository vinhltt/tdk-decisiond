using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.NamedPipes;
using Microsoft.Extensions.DependencyInjection;

namespace WindowsSpike;

/// <summary>Kestrel on a named pipe, the client of it, and a program that pretends to be the broker.</summary>
internal static class Pipes
{
    private static SecurityIdentifier Network => new(WellKnownSidType.NetworkSid, null);

    private static SecurityIdentifier Users => new(WellKnownSidType.BuiltinUsersSid, null);

    /// <param name="forUsers">Rights of every local user; null keeps the pipe to the account that serves it.</param>
    public static PipeSecurity SecurityFor(PipeAccessRights? forUsers, bool refuseNetwork)
    {
        var self = WindowsIdentity.GetCurrent().User!;
        var security = new PipeSecurity();

        // An administrator's token would otherwise make the group the owner, and a client could not recognize the account.
        security.SetOwner(self);
        security.AddAccessRule(new PipeAccessRule(self, PipeAccessRights.FullControl, AccessControlType.Allow));
        if (forUsers is { } rights)
        {
            security.AddAccessRule(new PipeAccessRule(Users, rights, AccessControlType.Allow));
        }

        if (refuseNetwork)
        {
            security.AddAccessRule(new PipeAccessRule(Network, PipeAccessRights.FullControl, AccessControlType.Deny));
        }

        return security;
    }

    public static WebApplication Build(
        string name, PipeSecurity security, Report report, string body, Action? onLock, bool registerTransport = true)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        var host = builder.WebHost.UseKestrelCore();
        if (registerTransport)
        {
            host.UseNamedPipes();
        }

        builder.Services.Configure<NamedPipeTransportOptions>(options =>
        {
            options.CurrentUserOnly = false;
            options.PipeSecurity = security;
        });
        host.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.ListenNamedPipe(name, listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.Use(next => connection =>
                {
                    DescribeClient(report, "accepted", connection.Features.Get<IConnectionNamedPipeFeature>()?.NamedPipe);
                    return next(connection);
                });
            });
        });

        var server = builder.Build();
        server.Run(async context =>
        {
            DescribeClient(report, "request", context.Features.Get<IConnectionNamedPipeFeature>()?.NamedPipe);
            if (context.Request.Path == "/lock")
            {
                context.Response.OnCompleted(() =>
                {
                    onLock?.Invoke();
                    return Task.CompletedTask;
                });
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            await context.Response.WriteAsync(body, context.RequestAborted);
        });
        return server;
    }

    private static void DescribeClient(Report report, string moment, NamedPipeServerStream? pipe)
    {
        if (pipe is null)
        {
            report.Add($"server.{moment}", "no pipe feature");
            return;
        }

        uint processId = 0;
        report.Try($"server.{moment}.client-pid", () =>
            Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out processId) != 0 ? processId : Native.Outcome(false));
        report.Try($"server.{moment}.client-account-of-process", () => Protection.AccountOfProcess(processId));
        report.Try($"server.{moment}.client-account-by-impersonation", () =>
        {
            SecurityIdentifier? user = null;
            var level = TokenImpersonationLevel.None;
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                user = identity.User;
                level = identity.ImpersonationLevel;
            });
            return $"{user}, level {level}";
        });
    }

    /// <summary>Whether the transport has to be registered on top of <c>UseKestrelCore</c>.</summary>
    public static async Task<int> RegistrationAsync(Arguments arguments, Report report)
    {
        foreach (var register in (bool[])[false, true])
        {
            try
            {
                await using var server = Build(
                    $"spike-registration-{register}", SecurityFor(null, true), report, "ok", null, register);
                await server.StartAsync();
                report.Add($"kestrel.registered-explicitly={register}", $"starts, {await CallAsync(".", $"spike-registration-{register}", null)}");
                await server.StopAsync();
            }
            catch (Exception exception)
            {
                report.Add($"kestrel.registered-explicitly={register}", $"{exception.GetType().Name}: {exception.Message}");
            }
        }

        return 0;
    }

    public static async Task<int> ServeAsync(Arguments arguments, Report report)
    {
        var name = arguments.Require("name");
        PipeAccessRights? rights = arguments.Get("users") switch
        {
            "read-write" => PipeAccessRights.ReadWrite,
            "read-write-create" => PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            _ => null,
        };
        var stop = new TaskCompletionSource();
        await using var server = Build(
            name, SecurityFor(rights, arguments.Has("refuse-network")), report,
            $"served by {Environment.ProcessId}", stop.SetResult);
        try
        {
            await server.StartAsync();
            report.Add("serve.start", "ok");
        }
        catch (Exception exception)
        {
            report.Add("serve.start", $"{exception.GetType().Name}: {exception.Message}");
            return 1;
        }

        await Task.WhenAny(stop.Task, Task.Delay(TimeSpan.FromSeconds(arguments.Number("seconds", 60))));
        await server.StopAsync();
        return 0;
    }

    /// <summary>Answers on somebody else's pipe name, and shows what it gets from a client.</summary>
    public static int Squat(Arguments arguments, Report report)
    {
        var name = arguments.Require("name");
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        var end = Stopwatch.StartNew();
        var seconds = arguments.Number("seconds", 30);
        var isFirst = true;
        while (end.Elapsed.TotalSeconds < seconds)
        {
            NamedPipeServerStream pipe;
            try
            {
                // With a list, the system would compare it with that of an existing pipe's creator; joining needs none.
                pipe = arguments.Has("join")
                    ? new NamedPipeServerStream(name, PipeDirection.InOut, -1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous)
                    : NamedPipeServerStreamAcl.Create(
                        name, PipeDirection.InOut, -1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            }
            catch (Exception exception)
            {
                report.Add("squat.create", $"{exception.GetType().Name}: {exception.Message}");
                return 1;
            }

            if (isFirst)
            {
                report.Add("squat.create", "ok");
                isFirst = false;
            }

            using (pipe)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, seconds - end.Elapsed.TotalSeconds)));
                try
                {
                    pipe.WaitForConnectionAsync(limit.Token).GetAwaiter().GetResult();
                    report.Add("squat.client-connected", "yes");
                    var buffer = new byte[4096];
                    var read = pipe.ReadAsync(buffer, limit.Token).AsTask().GetAwaiter().GetResult();
                    report.Add("squat.bytes-received", read);
                    report.Add("squat.received-secret-body", Encoding.ASCII.GetString(buffer, 0, read).Contains("sample-state", StringComparison.Ordinal));
                    DescribeClient(report, "squat", pipe);
                    pipe.Write("HTTP/1.1 200 OK\r\nContent-Length: 18\r\n\r\nserved by squatter"u8);
                    pipe.WaitForPipeDrain();
                }
                catch (Exception exception) when (exception is IOException or OperationCanceledException)
                {
                    report.Add("squat.ended", exception.GetType().Name);
                }
            }
        }

        return 0;
    }

    public static async Task<int> ConnectAsync(Arguments arguments, Report report)
    {
        var name = arguments.Require("name");
        var server = arguments.Get("server") ?? ".";
        var times = arguments.Number("times", 1);
        for (var attempt = 0; attempt < times; attempt++)
        {
            report.Add("client.result", await CallAsync(server, name, attempt < times - 1 ? null : report, arguments.Get("path") ?? "/status", arguments.Get("expect-owner")));
        }

        return 0;
    }

    /// <param name="expectedOwner">Nothing is sent when the pipe belongs to another account.</param>
    public static async Task<string> CallAsync(
        string server, string name, Report? report, string path = "/status", string? expectedOwner = null)
    {
        var connecting = new Stopwatch();
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, cancellationToken) =>
            {
                var pipe = new NamedPipeClientStream(
                    server, name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                try
                {
                    connecting.Start();
                    await pipe.ConnectAsync(200, cancellationToken);
                    var owner = DescribeServer(pipe, report);
                    if (expectedOwner is not null && owner != expectedOwner)
                    {
                        throw new UnauthorizedAccessException($"refused: the pipe belongs to {owner}; nothing was sent");
                    }

                    return pipe;
                }
                catch
                {
                    await pipe.DisposeAsync();
                    throw;
                }
                finally
                {
                    connecting.Stop();
                }
            },
        })
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        try
        {
            using var content = new StringContent("sample-state");
            using var response = path == "/status"
                ? await client.PostAsync(new Uri("http://localhost/status"), content)
                : await client.PostAsync(new Uri("http://localhost" + path), null);
            return $"{(int)response.StatusCode} '{await response.Content.ReadAsStringAsync()}'";
        }
        catch (Exception exception)
        {
            var cause = exception.InnerException ?? exception;
            return $"{exception.GetType().Name} <- {cause.GetType().Name}: {cause.Message} (after {connecting.ElapsedMilliseconds} ms)";
        }
    }

    private static string? DescribeServer(NamedPipeClientStream pipe, Report? report)
    {
        string? owner = null;
        try
        {
            owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))?.Value;
        }
        catch (Exception exception)
        {
            report?.Add("client.pipe-owner-failure", $"{exception.GetType().Name}: {exception.Message}");
        }

        report?.Add("client.pipe-owner", owner);
        uint processId = 0;
        report?.Try("client.server-pid", () =>
            Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out processId) != 0 ? processId : Native.Outcome(false));
        report?.Try("client.server-account-of-process", () => Protection.AccountOfProcess(processId));
        report?.Try("client.service-manager-pid", () => ServiceHost.ProcessIdOf(ServiceHost.Name));
        return owner;
    }
}
