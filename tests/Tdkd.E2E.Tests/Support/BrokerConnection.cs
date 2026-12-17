using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.E2E.Tests.Support;

/// <summary>Speaks to the broker without <c>tdkd</c>, as a program that wants more than the client offers would.</summary>
internal sealed class BrokerConnection(string socketPath) : IDisposable
{
    public const string SystemOnePath = "/v1/systemone";

    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectCallback = async (_, cancellationToken) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        },
    })
    {
        BaseAddress = new Uri("http://tdkd-broker"),
        DefaultRequestHeaders = { { BrokerProtocol.VersionHeader, BrokerProtocol.Version } },
    };

    /// <param name="more">Further headers, such as ones that try to override what the broker decides.</param>
    public async Task<(int Status, string? Error, string Body)> ForwardAsync(
        string path = SystemOnePath,
        string method = "POST",
        string profile = BrokerSandbox.Profile,
        string binding = BrokerSandbox.Endpoint,
        string body = """{"model":"sample-model-1"}""",
        params (string Name, string Value)[] more)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        foreach (var (name, value) in more.Concat(
        [
            (BrokerProtocol.ProfileHeader, profile),
            (BrokerProtocol.BindingHeader, binding),
            (BrokerProtocol.UpstreamMethodHeader, method),
            (BrokerProtocol.UpstreamPathHeader, path),
        ]))
        {
            Assert.True(request.Headers.TryAddWithoutValidation(name, value));
        }

        using var response = await _http.SendAsync(request);
        var error = response.Headers.TryGetValues(BrokerProtocol.ErrorHeader, out var codes) ? codes.Single() : null;
        return ((int)response.StatusCode, error, await response.Content.ReadAsStringAsync());
    }

    public async Task<BrokerStatus> GetStatusAsync() => JsonSerializer.Deserialize(
        await _http.GetByteArrayAsync(BrokerProtocol.StatusPath), ContractsJsonContext.Default.BrokerStatus)!;

    public void Dispose() => _http.Dispose();
}
