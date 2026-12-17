using Tdkd.Client.Update;

namespace Tdkd.Client.Tests.Update;

public class ReleaseUpdateCheckTests
{
    [Fact]
    public async Task An_unknown_answer_is_null()
    {
        IUpdateCheck check = new ReleaseUpdateCheck();

        Assert.Null(await check.FindNewerVersionAsync("1.0.0", TestContext.Current.CancellationToken));
    }
}
