using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>A pipe that this test serves as the current user. It counts what arrives and never answers.</summary>
[SupportedOSPlatform("windows")]
internal sealed class PipeServer : IAsyncDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly TaskCompletionSource _firstBytes = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task<int> _received;

    public PipeServer(string name)
    {
        Name = name;
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();

        // Without this, the pipe of an administrator belongs to the group of all administrators.
        security.SetOwner(identity.User!);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        _pipe = NamedPipeServerStreamAcl.Create(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        _received = CountAsync();
    }

    public string Name { get; }

    /// <summary>Completes when a client sent something.</summary>
    public Task FirstBytes => _firstBytes.Task;

    /// <summary>Completes when the client is gone.</summary>
    public Task<int> ReceivedBytes => _received;

    public void HangUp() => _pipe.Disconnect();

    public async ValueTask DisposeAsync()
    {
        await _pipe.DisposeAsync();
        await _received.ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private async Task<int> CountAsync()
    {
        await _pipe.WaitForConnectionAsync();
        var buffer = new byte[4096];
        var total = 0;
        try
        {
            while (await _pipe.ReadAsync(buffer) is var count and > 0)
            {
                total += count;
                _firstBytes.TrySetResult();
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // This side hung up.
        }

        return total;
    }
}
