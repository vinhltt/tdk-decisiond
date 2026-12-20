using System.Security.Cryptography;
using System.Text;

namespace Tdkd.TestSupport;

/// <summary>
/// A random value that looks like a provider key and opens nothing. Tests put it where a key goes and then search every
/// output for it.
/// </summary>
public sealed class SentinelKey
{
    private const string Prefix = "sk-sample-";

    private SentinelKey(string value) => Value = value;

    public string Value { get; }

    public byte[] Bytes => Encoding.ASCII.GetBytes(Value);

    public static SentinelKey Create() => new(Prefix + RandomNumberGenerator.GetHexString(48, lowercase: true));

    /// <summary>The same value in another process, which got it through a pipe.</summary>
    internal static SentinelKey FromText(string value) =>
        value.StartsWith(Prefix, StringComparison.Ordinal) ? new(value) : throw new FormatException("Not a sentinel key");

    /// <summary>
    /// Writes the value to a file only this user can read, for <see cref="Pty.PtyStep.TypeFile"/> and leak scans with
    /// <c>grep -F -f</c>.
    /// </summary>
    public string WriteTo(TemporaryDirectory directory)
    {
        var file = directory.PathOf($"sentinel-{Guid.NewGuid():N}");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(file, options);
        stream.Write(Bytes);
        return file;
    }

    /// <summary>Looks for the random part, so a value printed without its prefix is found as well.</summary>
    public bool IsIn(string text) => text.Contains(Value[Prefix.Length..], StringComparison.OrdinalIgnoreCase);

    public bool IsIn(ReadOnlySpan<byte> bytes) => bytes.IndexOf(Bytes.AsSpan(Prefix.Length)) >= 0;

    /// <summary>Keeps the value out of test names and assertion messages.</summary>
    public override string ToString() => "SentinelKey";
}
