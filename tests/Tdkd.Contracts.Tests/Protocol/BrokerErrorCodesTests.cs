using System.Reflection;
using System.Text.Json;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Contracts.Tests.Protocol;

public class BrokerErrorCodesTests
{
    [Fact]
    public void Table_lists_every_code_once()
    {
        var constants = typeof(BrokerErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.Equal(constants.Order(), BrokerErrorCodes.All.Select(info => info.Code).Order());
    }

    [Fact]
    public void Every_code_maps_to_an_http_error_and_a_client_exit_code()
    {
        Assert.All(BrokerErrorCodes.All, info =>
        {
            Assert.InRange(info.HttpStatus, 400, 599);
            var exit = Assert.Single(ExitCodes.All, exit => exit.Code == info.ExitCode);
            Assert.True(exit.UsedBy.HasFlag(ExitCodeUser.Client));
            Assert.NotEqual(ExitCodes.Success, exit.Code);
        });
    }

    [Theory]
    [InlineData(BrokerErrorCodes.BudgetExhausted, 30)]
    [InlineData(BrokerErrorCodes.ProfileNotUnlocked, 21)]
    [InlineData(BrokerErrorCodes.RouteNotAllowed, 31)]
    [InlineData(BrokerErrorCodes.ProtocolMismatch, 50)]
    public void Find_returns_the_exit_code(string code, int exitCode)
    {
        Assert.Equal(exitCode, BrokerErrorCodes.Find(code)?.ExitCode);
    }

    [Fact]
    public void Find_returns_null_for_an_unknown_code()
    {
        Assert.Null(BrokerErrorCodes.Find("sample_unknown"));
    }

    [Fact]
    public void Error_body_has_exactly_code_and_message()
    {
        var error = new BrokerError { Code = BrokerErrorCodes.RouteNotAllowed, Message = "sample message" };

        Assert.Equal(
            """{"code":"route_not_allowed","message":"sample message"}""",
            JsonSerializer.Serialize(error, ContractsJsonContext.Default.BrokerError));
    }

    [Theory]
    [InlineData("""{"code":"route_not_allowed"}""")]
    [InlineData("""{"code":null,"message":"sample"}""")]
    public void Incomplete_error_body_is_rejected(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, ContractsJsonContext.Default.BrokerError));
    }
}
