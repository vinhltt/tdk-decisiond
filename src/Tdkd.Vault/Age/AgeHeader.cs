using System.Security.Cryptography;
using System.Text;

namespace Tdkd.Vault.Age;

/// <summary>One entry of an age header. It wraps the file key for one recipient or one passphrase.</summary>
internal sealed class AgeStanza(string type, string[] arguments, byte[] body)
{
    public string Type { get; } = type;

    public string[] Arguments { get; } = arguments;

    public byte[] Body { get; } = body;
}

/// <summary>The text part at the start of an age file.</summary>
internal sealed class AgeHeader
{
    private const string VersionLine = "age-encryption.org/v1";
    private const string StanzaMark = "-> ";
    private const string EndMark = "---";
    private const int BodyColumns = 64;
    private const int MacLength = HMACSHA256.HashSizeInBytes;

    private readonly byte[] _mac;
    private readonly int _authenticatedLength;

    private AgeHeader(List<AgeStanza> stanzas, byte[] mac, int authenticatedLength, int length)
    {
        Stanzas = stanzas;
        _mac = mac;
        _authenticatedLength = authenticatedLength;
        Length = length;
    }

    public IReadOnlyList<AgeStanza> Stanzas { get; }

    /// <summary>Number of bytes before the content.</summary>
    public int Length { get; }

    /// <exception cref="AgeException"><see cref="AgeError.InvalidHeader"/>.</exception>
    public static AgeHeader Parse(ReadOnlySpan<byte> file)
    {
        var lines = new LineReader(file);
        if (lines.Next() != VersionLine)
        {
            throw Invalid("The file is not an age file of version 1");
        }

        var stanzas = new List<AgeStanza>();
        while (true)
        {
            var start = lines.Position;
            var line = lines.Next();
            if (line.StartsWith(StanzaMark, StringComparison.Ordinal))
            {
                stanzas.Add(ParseStanza(line[StanzaMark.Length..], ref lines));
                continue;
            }

            if (stanzas.Count == 0 || !line.StartsWith(EndMark + " ", StringComparison.Ordinal))
            {
                throw Invalid("The age header has an unknown line");
            }

            var mac = DecodeBase64(line[(EndMark.Length + 1)..]);
            return mac.Length == MacLength
                ? new AgeHeader(stanzas, mac, start + EndMark.Length, lines.Position)
                : throw Invalid("The age header has a wrong checksum length");
        }
    }

    public static byte[] Write(IReadOnlyList<AgeStanza> stanzas, ReadOnlySpan<byte> fileKey)
    {
        var text = new StringBuilder(VersionLine).Append('\n');
        foreach (var stanza in stanzas)
        {
            text.Append(StanzaMark).AppendJoin(' ', [stanza.Type, .. stanza.Arguments]).Append('\n');

            // The body ends with a line shorter than the others, which is empty when the last full line ends the body.
            var body = EncodeBase64(stanza.Body);
            for (var start = 0; start <= body.Length; start += BodyColumns)
            {
                text.Append(body.AsSpan(start, Math.Min(BodyColumns, body.Length - start))).Append('\n');
            }
        }

        text.Append(EndMark);
        var mac = new byte[MacLength];
        ComputeMac(Encoding.ASCII.GetBytes(text.ToString()), fileKey, mac);
        return Encoding.ASCII.GetBytes(text.Append(' ').Append(EncodeBase64(mac)).Append('\n').ToString());
    }

    /// <summary>Checks that the header was written by someone who knows the file key.</summary>
    /// <exception cref="AgeException"><see cref="AgeError.HeaderChanged"/>.</exception>
    public void Verify(ReadOnlySpan<byte> file, ReadOnlySpan<byte> fileKey)
    {
        Span<byte> expected = stackalloc byte[MacLength];
        ComputeMac(file[.._authenticatedLength], fileKey, expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, _mac))
        {
            throw new AgeException(AgeError.HeaderChanged, "The age header was changed");
        }
    }

    public static string EncodeBase64(ReadOnlySpan<byte> data) => Convert.ToBase64String(data).TrimEnd('=');

    /// <summary>Decodes base64 without padding. Each value has exactly one accepted spelling.</summary>
    /// <exception cref="AgeException"><see cref="AgeError.InvalidHeader"/>.</exception>
    public static byte[] DecodeBase64(string text)
    {
        var padded = text.PadRight((text.Length + 3) / 4 * 4, '=');
        var data = new byte[padded.Length / 4 * 3];
        return Convert.TryFromBase64String(padded, data, out var length) && EncodeBase64(data.AsSpan(0, length)) == text
            ? data[..length]
            : throw Invalid("The age header has malformed base64");
    }

    public static AgeException Invalid(string message) => new(AgeError.InvalidHeader, message);

    private static AgeStanza ParseStanza(string arguments, ref LineReader lines)
    {
        var parts = arguments.Split(' ');
        if (parts.Contains(""))
        {
            throw Invalid("The age header has an empty argument");
        }

        var body = new List<byte>();
        string line;
        do
        {
            line = lines.Next();
            if (line.Length > BodyColumns)
            {
                throw Invalid("The age header has a line that is too long");
            }

            body.AddRange(DecodeBase64(line));
        }
        while (line.Length == BodyColumns);

        return new AgeStanza(parts[0], parts[1..], [.. body]);
    }

    private static void ComputeMac(ReadOnlySpan<byte> header, ReadOnlySpan<byte> fileKey, Span<byte> mac)
    {
        Span<byte> key = stackalloc byte[HMACSHA256.HashSizeInBytes];
        try
        {
            HKDF.DeriveKey(HashAlgorithmName.SHA256, fileKey, key, salt: [], info: "header"u8);
            HMACSHA256.HashData(key, header, mac);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private ref struct LineReader(ReadOnlySpan<byte> file)
    {
        private readonly ReadOnlySpan<byte> _file = file;

        public int Position { get; private set; }

        /// <summary>Returns the next line without its line feed. A header holds only printable ASCII.</summary>
        public string Next()
        {
            var rest = _file[Position..];
            var length = rest.IndexOf((byte)'\n');
            if (length < 0)
            {
                throw Invalid("The age header is cut off");
            }

            var line = rest[..length];
            if (line.ContainsAnyExceptInRange((byte)' ', (byte)'~'))
            {
                throw Invalid("The age header has an invalid character");
            }

            Position += length + 1;
            return Encoding.ASCII.GetString(line);
        }
    }
}
