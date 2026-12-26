using System.Text.RegularExpressions;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Live;

/// <summary>
/// Words what the client printed for the log of the job, which anyone can read. The client shows the answer to a refused key as it
/// came, and a provider can quote a part of the key in it. The search for keys before the log is shown finds only a whole one.
/// </summary>
internal static partial class PublicLog
{
    public static string ErrorOf(ProcessResult result) => RefusedKey().IsMatch(result.StandardError)
        ? "(a provider refused the key or the account; its answer is not shown here, but the audit log has the status and the code)"
        : result.StandardError;

    [GeneratedRegex("HTTP 40[123]")]
    private static partial Regex RefusedKey();
}
