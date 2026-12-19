using Tdkd.Broker.Platform;
using Tdkd.Broker.Platform.Linux;

namespace Tdkd.Broker.Tests.Platform.Linux;

public class LinuxAccountsTests
{
    private static readonly LinuxAccounts Accounts = new(
        """
        root:x:0:0:root:/root:/bin/bash
        sample:x:1000:1001:Sample,,,:/home/sample:/bin/bash

        broken:x:many:1001::/:/bin/sh
        short:x
        sample:x:1002:1002::/:/bin/sh
        """);

    [Fact]
    public void An_account_is_found_by_name_and_by_id()
    {
        Assert.Equal(new UnixAccount("sample", 1000, 1001), Accounts.Find("sample"));
        Assert.Equal("root", Accounts.Find(0)?.Name);
    }

    [Theory]
    [InlineData("broken")]
    [InlineData("short")]
    [InlineData("sam")]
    [InlineData("")]
    public void A_damaged_or_missing_line_is_no_account(string name) => Assert.Null(Accounts.Find(name));
}
