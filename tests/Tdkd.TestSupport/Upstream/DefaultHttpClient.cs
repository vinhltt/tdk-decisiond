using System.Diagnostics;
using System.Net.Http.Headers;
using Tdkd.TestSupport.Helper;

namespace Tdkd.TestSupport.Upstream;

/// <summary>
/// A program that sends a bearer token with an ordinary .NET client. Such a client follows proxy and certificate settings in
/// the environment, so it shows that a trap built from them works before a test claims that the broker ignores the trap.
/// </summary>
public static class DefaultHttpClient
{
    /// <returns>Exit code 0 and the status on standard output, or 1 and the type of the failure.</returns>
    public static Task<ProcessResult> RunAsync(
        string address, string tokenFile, IReadOnlyDictionary<string, string?> environment) =>
        ProcessRunner.RunAsync(
            DotnetHost.FileName,
            [HelperProgram.AssemblyFile, HelperProgram.SendBearer, address, tokenFile],
            new ProcessOptions { Environment = environment });

    /// <summary>Starts the same program without waiting for it. The caller ends it.</summary>
    public static Process Start(string address, string tokenFile, IReadOnlyDictionary<string, string?> environment) =>
        ProcessRunner.Start(
            DotnetHost.FileName,
            [HelperProgram.AssemblyFile, HelperProgram.SendBearer, address, tokenFile],
            new ProcessOptions { Environment = environment });

    internal static int Send(string address, string tokenFile)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", File.ReadAllText(tokenFile).Trim());
        try
        {
            using var response = client.Send(request);
            Console.WriteLine((int)response.StatusCode);
            return 0;
        }
        catch (HttpRequestException exception)
        {
            Console.WriteLine(exception.HttpRequestError);
            return 1;
        }
    }
}
