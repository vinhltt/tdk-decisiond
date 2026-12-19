using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.TestSupport;

public class TerminalTextTests
{
    private const string Recorded =
        "\u001b[?9001h\u001b[?1004h\u001b[?25l\u001b[2J\u001b[m\u001b[HVault passphrase:\u001b[1C\u001b]0;C:\\sample.exe\u0007\u001b[?25h"
        + "\r\na\u001b[3Cb\u001b[K\u001b]0;title\u001b\\\u001b(B\u001b[5;1Hnext";

    [Fact]
    public void Drawing_commands_become_the_text_they_show()
    {
        var text = new TerminalText();

        text.Add(Recorded);

        Assert.Equal("Vault passphrase: \r\na   b\r\nnext", text.ToString());
    }

    [Fact]
    public void A_command_may_arrive_in_pieces()
    {
        var text = new TerminalText();

        foreach (var character in Recorded)
        {
            text.Add([character]);
        }

        Assert.Equal("Vault passphrase: \r\na   b\r\nnext", text.ToString());
    }
}
