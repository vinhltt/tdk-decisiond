using System.Text;
using Tdkd.Client.Decisions;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Decisions;

public sealed class RequestInputTests : IDisposable
{
    private readonly TemporaryDirectory _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Reads_text_with_or_without_a_byte_order_mark()
    {
        var plain = FileWith("Đúng không?"u8.ToArray());
        var marked = FileWith([.. Encoding.UTF8.Preamble, .. "Đúng không?"u8]);

        Assert.Equal("Đúng không?", RequestInput.ReadFile(plain));
        Assert.Equal("Đúng không?", RequestInput.ReadFile(marked));
    }

    [Fact]
    public void A_missing_file_a_folder_and_binary_content_are_usage_errors()
    {
        AssertUsageError("cannot read", () => RequestInput.ReadFile(_folder.PathOf("missing")));
        AssertUsageError("cannot read", () => RequestInput.ReadFile(_folder.Root));
        AssertUsageError("not UTF-8", () => RequestInput.ReadFile(FileWith([0xff, 0xfe, 0x00])));
    }

    [Fact]
    public void Input_without_an_end_stops_at_the_size_limit()
    {
        AssertUsageError("larger than 10 MiB", () => RequestInput.ReadText(new EndlessStream(), "standard input"));
    }

    private string FileWith(byte[] content)
    {
        var path = _folder.PathOf(Path.GetRandomFileName());
        File.WriteAllBytes(path, content);
        return path;
    }

    private static void AssertUsageError(string mentioned, Action action)
    {
        var failure = Assert.Throws<ClientException>(action);
        Assert.Equal(ExitCodes.InvalidUsage, failure.ExitCode);
        Assert.Contains(mentioned, failure.Message);
    }

    private sealed class EndlessStream : MemoryStream
    {
        public override int Read(Span<byte> buffer)
        {
            buffer.Fill((byte)'a');
            return buffer.Length;
        }
    }
}
