using Tdkd.Broker.Hardening.Windows;

namespace Tdkd.Broker.Tests.Hardening.Windows;

public class ReleasableWriterTests
{
    [Fact]
    public void Nothing_reaches_the_target_after_the_release()
    {
        var target = new StringWriter { NewLine = "\n" };
        using var writer = new ReleasableWriter(target);

        writer.Write("a");
        writer.Write('b');
        writer.Write(['c', 'd'], 1, 1);
        writer.WriteLine("e");
        writer.Flush();
        writer.Release();
        writer.WriteLine("late");
        writer.Write('x');
        writer.Flush();

        Assert.Equal("abde\n", target.ToString());
    }
}
