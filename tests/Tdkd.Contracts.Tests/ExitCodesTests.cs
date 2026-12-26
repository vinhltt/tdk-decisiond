using System.Reflection;

namespace Tdkd.Contracts.Tests;

public class ExitCodesTests
{
    [Fact]
    public void Codes_are_unique()
    {
        Assert.Equal(ExitCodes.All.Count, ExitCodes.All.Select(info => info.Code).Distinct().Count());
    }

    [Fact]
    public void Table_lists_every_constant_with_its_name()
    {
        var constants = typeof(ExitCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .ToDictionary(field => field.Name, field => (int)field.GetRawConstantValue()!);

        Assert.Equal(constants, ExitCodes.All.ToDictionary(info => info.Name, info => info.Code));
    }

    [Fact]
    public void Published_numbers_do_not_change()
    {
        int[] published = [0, 2, 20, 21, 22, 30, 31, 40, 41, 42, 43, 44, 50, 60, 61, 62, 63, 64, 65, 70, 130, 143];

        Assert.Equal(published, ExitCodes.All.Select(info => info.Code));
    }

    [Theory]
    [InlineData(ExitCodes.BrokerLocked, ExitCodeUser.Client)]
    [InlineData(ExitCodes.NoTerminal, ExitCodeUser.Broker)]
    [InlineData(ExitCodes.InternalError, ExitCodeUser.Both)]
    public void Table_says_which_binary_returns_a_code(int code, ExitCodeUser usedBy)
    {
        Assert.Equal(usedBy, ExitCodes.All.Single(info => info.Code == code).UsedBy);
    }
}
