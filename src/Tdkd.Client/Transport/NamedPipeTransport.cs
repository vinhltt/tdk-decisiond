using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Transport;

/// <summary>The broker's named pipe on Windows.</summary>
/// <remarks>
/// This version cannot tell which account serves a pipe. It therefore never connects, because the content of a request must
/// not reach an unknown program.
/// </remarks>
internal sealed class NamedPipeTransport : IBrokerTransport
{
    public Task<ConnectResult> ConnectAsync(BrokerAddress address, CancellationToken cancellationToken) =>
        Task.FromResult(new ConnectResult(null, "this version of tdkd cannot reach a broker on Windows yet"));
}
