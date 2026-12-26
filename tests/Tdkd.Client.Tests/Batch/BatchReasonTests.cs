using System.Reflection;
using Tdkd.Client.Batch;
using Tdkd.Client.Fallback;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Tests.Batch;

/// <summary>Programs compare these words, so a failure never gets one that is not in the set.</summary>
public class BatchReasonTests
{
    private static readonly HashSet<string> Known =
    [
        .. WordsOf(typeof(BatchReason)), .. WordsOf(typeof(FallbackReason)), .. BrokerErrorCodes.All.Select(info => info.Code),
    ];

    [Fact]
    public void Every_failure_has_a_word_of_the_set()
    {
        var failures =
            from kind in Enum.GetValues<FailureKind>()
            from exitCode in ExitCodes.All
            from code in BrokerErrorCodes.All.Select(info => info.Code).Append("sample_code_of_a_newer_broker").Append(null)
            select new ClientException(exitCode.Code, "sample") { Kind = kind, BrokerCode = code };

        Assert.All(failures, failure => Assert.Contains(BatchReason.Of(failure), Known));
    }

    [Theory]
    [InlineData(ExitCodes.BrokerLocked, "broker_locked")]
    [InlineData(ExitCodes.ProtocolMismatch, "protocol_mismatch")]
    [InlineData(ExitCodes.UpstreamFailed, "broker_unusable")]
    public void A_broker_that_cannot_be_used_is_told_apart_by_the_exit_code(int exitCode, string reason)
    {
        var failure = new ClientException(exitCode, "sample") { Kind = FailureKind.BrokerUnusable };

        Assert.Equal((reason, true), (BatchReason.Of(failure), BatchReason.StopsBatch(failure)));
    }

    private static IEnumerable<string> WordsOf(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (string)field.GetRawConstantValue()!);
}
