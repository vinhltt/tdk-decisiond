using System.Text;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>
/// Writes to another writer until it is released, and to nothing afterwards. Windows gives the number of a closed handle to
/// the next file or connection, so a late message to the closed console could end up there.
/// </summary>
internal sealed class ReleasableWriter(TextWriter target) : TextWriter
{
    private volatile TextWriter _target = target;

    public override Encoding Encoding => _target.Encoding;

    public override void Write(char value) => _target.Write(value);

    public override void Write(char[] buffer, int index, int count) => _target.Write(buffer, index, count);

    public override void Write(ReadOnlySpan<char> buffer) => _target.Write(buffer);

    public override void Write(string? value) => _target.Write(value);

    public override void WriteLine(string? value) => _target.WriteLine(value);

    public override void Flush() => _target.Flush();

    public void Release() => _target = Null;
}
