using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>The three calls of the socket protocol. There is no call that takes or returns a key.</summary>
internal sealed class RequestHandler(
    RouteTable table,
    Forwarder forwarder,
    IBudgetLedger ledger,
    DaemonPolicy policy,
    KeyUse keyUse)
{
    /// <summary>The version this program was built as, as its version option prints it.</summary>
    public static string ProgramVersion { get; } =
        typeof(RequestHandler).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";

    /// <summary>The key of the connection item that tells when the caller has closed the connection.</summary>
    public static readonly object ConnectionClosedItem = new();

    /// <summary>Well below the time in which the caller expects an answer.</summary>
    private static readonly TimeSpan LastCountTime = TimeSpan.FromSeconds(1);

    private static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>
    {
        [BrokerErrorCodes.InvalidRequest] = "The request is not a call the broker knows",
        [BrokerErrorCodes.RequestTooLarge] = "The request body is larger than the broker forwards",
        [BrokerErrorCodes.ProtocolMismatch] = "The client and the broker speak different protocol versions",
        [BrokerErrorCodes.ProfileNotFound] = "The vault has no such profile",
        [BrokerErrorCodes.ProfileNotUnlocked] = "The profile is not unlocked",
        [BrokerErrorCodes.BindingNotFound] = "The profile has no such provider or endpoint",
        [BrokerErrorCodes.RouteNotAllowed] = "This method and path are not on the list of allowed routes",
        [BrokerErrorCodes.ModelNotAllowed] = "The profile does not allow this model",
        [BrokerErrorCodes.BudgetExhausted] = "The daily budget of this profile and provider is used up",
        [BrokerErrorCodes.UpstreamUnreachable] = "The upstream could not be reached",
        [BrokerErrorCodes.UpstreamTlsFailed] = "The upstream's certificate was not accepted",
        [BrokerErrorCodes.UpstreamTimeout] = "The upstream did not answer in time",
        [BrokerErrorCodes.UpstreamResponseTooLarge] = "The upstream's answer is larger than the broker passes on",
        [BrokerErrorCodes.UpstreamResponseWithheld] =
            "The upstream's answer was not passed on, because it repeats the key or could not be checked for it",
        [BrokerErrorCodes.LockNotAllowed] = "This broker runs as a service, and only an administrator can stop it",
        [BrokerErrorCodes.InternalError] = "The broker failed to handle the request",
    };

    public async Task HandleAsync(HttpContext context)
    {
        context.Response.Headers[BrokerProtocol.VersionHeader] = BrokerProtocol.Version;
        try
        {
            if (Header(context, BrokerProtocol.VersionHeader) != BrokerProtocol.Version)
            {
                await WriteErrorAsync(context, BrokerErrorCodes.ProtocolMismatch);
                return;
            }

            switch (context.Request.Method, context.Request.Path.Value)
            {
                case ("POST", BrokerProtocol.LockPath) when !policy.CanBeLocked:
                    await WriteErrorAsync(context, BrokerErrorCodes.LockNotAllowed);
                    break;
                case ("POST", BrokerProtocol.LockPath):
                    await LockAsync(context);
                    break;
                case var _ when !keyUse.IsAllowed():
                    // Looks like a broker that has ended, which it is about to be. A client then tries the address again
                    // and finds the next broker there, or none.
                    context.Abort();
                    break;
                case ("GET", BrokerProtocol.StatusPath):
                    await WriteStatusAsync(context);
                    break;
                case ("POST", BrokerProtocol.ForwardPath):
                    await ForwardAsync(context);
                    break;
                default:
                    await WriteErrorAsync(context, BrokerErrorCodes.InvalidRequest);
                    break;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException && !context.Response.HasStarted)
        {
            // Nothing of the failure is passed on: its message could quote a header or a body.
            await WriteErrorAsync(context, BrokerErrorCodes.InternalError);
        }
    }

    private async Task ForwardAsync(HttpContext context)
    {
        var call = new ForwardCall(
            Header(context, BrokerProtocol.ProfileHeader),
            Header(context, BrokerProtocol.BindingHeader),
            Header(context, BrokerProtocol.UpstreamMethodHeader),
            Header(context, BrokerProtocol.UpstreamPathHeader),
            context.Features.Get<IConnectionItemsFeature>()?.Items.TryGetValue(typeof(BrokerPeer), out var peer) == true
                ? (BrokerPeer?)peer
                : null);

        if (!keyUse.TryBegin())
        {
            context.Abort();
            return;
        }

        ForwardOutcome outcome;
        try
        {
            outcome = await forwarder.ForwardAsync(
                call, context.Request.Body, context.Request.ContentLength, context.RequestAborted, keyUse);
        }
        finally
        {
            keyUse.End();
        }

        if (outcome.ClientGone || outcome.KeysWiped)
        {
            context.Abort();
        }
        else if (outcome.Error is not null)
        {
            await WriteErrorAsync(context, outcome.Error, outcome.Advice);
        }
        else
        {
            context.Response.StatusCode = outcome.Status;
            context.Response.ContentType = outcome.ContentType;
            if (outcome.RetryAfter is { } seconds)
            {
                context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            }

            await WriteBodyAsync(context, outcome.Body);
        }
    }

    private async Task LockAsync(HttpContext context)
    {
        // The keys are gone before the caller hears that they are.
        keyUse.Wipe();
        context.Response.OnCompleted(() =>
        {
            keyUse.Stop(BrokerDaemon.StoppedByLock);
            return Task.CompletedTask;
        });
        if (Header(context, BrokerProtocol.FinalStatusHeader) is null)
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
        }
        else
        {
            try
            {
                // What still runs can be counted until it has ended, which is at once, because it was canceled.
                await keyUse.Unused.WaitAsync(LastCountTime);
            }
            catch (TimeoutException)
            {
                // The caller waits too. What is counted by now is better than nothing.
            }

            await WriteStatusAsync(context);
        }

        await LetTheCallerReadAsync(context);
    }

    /// <summary>
    /// Stopping closes the connection, and a pipe of Windows then drops what its client has not read yet. The caller closes the
    /// connection once it has the answer, so the broker stops only then, or when the caller has had the time to read.
    /// </summary>
    private static async Task LetTheCallerReadAsync(HttpContext context)
    {
        // Once the answer is complete, the request is no longer aborted when the caller leaves, but the connection still ends.
        var items = context.Features.Get<IConnectionItemsFeature>()?.Items;
        var callerLeft = items?.TryGetValue(ConnectionClosedItem, out var item) == true && item is CancellationToken closed
            ? closed
            : CancellationToken.None;
        try
        {
            await context.Response.CompleteAsync();
            await Task.Delay(BrokerDaemon.AnswerTime, callerLeft);
        }
        catch (OperationCanceledException)
        {
            // The caller has closed the connection.
        }
    }

    private Task WriteStatusAsync(HttpContext context)
    {
        var status = new BrokerStatus
        {
            Version = ProgramVersion,
            Protection = policy.Protection,
            ExpiresAt = keyUse.ExpiresAt,
            Profiles = [.. table.Profiles.Select(profile => new UnlockedProfile
            {
                Name = profile.Name,
                DefaultBinding = profile.DefaultBinding,
                Bindings = [.. profile.Bindings.Select(DescribeBinding)],
            })],
        };
        context.Response.ContentType = "application/json";
        return WriteBodyAsync(context, JsonSerializer.SerializeToUtf8Bytes(status, ContractsJsonContext.Default.BrokerStatus));
    }

    private BindingStatus DescribeBinding(UnlockedBinding binding)
    {
        var usage = ledger.GetUsage(binding.Id);
        return new BindingStatus
        {
            Name = binding.Name,
            Kind = binding.Kind,
            Origin = binding.Origin.ToString(),
            Format = binding.Format,
            KeySource = binding.KeySource,
            AllowedModels = binding.AllowedModels,
            Budget = new BudgetStatus
            {
                Day = usage.Day,
                RequestsUsed = usage.Requests,
                RequestsLimit = binding.Budget.RequestsPerDay,
                InputTokensUsed = usage.InputTokens,
                InputTokensLimit = binding.Budget.InputTokensPerDay,
            },
        };
    }

    private static Task WriteErrorAsync(HttpContext context, string code, string? advice = null)
    {
        var info = BrokerErrorCodes.Find(code)!;
        context.Response.StatusCode = info.HttpStatus;
        context.Response.ContentType = "application/json";
        context.Response.Headers[BrokerProtocol.ErrorHeader] = code;
        var message = advice is null ? Messages[code] : $"{Messages[code]}. {advice}";
        var error = new BrokerError { Code = code, Message = message };
        return WriteBodyAsync(context, JsonSerializer.SerializeToUtf8Bytes(error, ContractsJsonContext.Default.BrokerError));
    }

    private static async Task WriteBodyAsync(HttpContext context, byte[] body)
    {
        // A status that says "no content" must not announce a body, not even an empty one.
        var status = context.Response.StatusCode;
        if (body.Length == 0 && (status < 200 || status is StatusCodes.Status204NoContent or StatusCodes.Status304NotModified))
        {
            return;
        }

        context.Response.ContentLength = body.Length;
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    /// <summary>Returns a header that was sent exactly once, and null otherwise.</summary>
    private static string? Header(HttpContext context, string name) =>
        context.Request.Headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
}
