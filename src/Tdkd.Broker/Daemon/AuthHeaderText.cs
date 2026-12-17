using System.Runtime.InteropServices;
using System.Text;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// The value of one authentication header, ready to be sent. This is the one place where a key is text: the HTTP client
/// takes header values only as text.
/// </summary>
/// <remarks>
/// The text is allocated once per binding at unlock, pinned so that the garbage collector never copies it, filled in place
/// from the key bytes, and overwritten with zeros when the broker locks. No intermediate text of the key ever exists.
/// What cannot be controlled from here are the copies the HTTP and TLS layers make in their own buffers while a request is
/// on its way; those are protected like the rest of the process memory, by making it unreadable for other processes.
/// </remarks>
internal sealed unsafe class AuthHeaderText : IDisposable
{
    /// <summary>Longer than any provider key; a terminal line cannot carry more either.</summary>
    public const int MaxKeyBytes = 4096;

    /// <summary>
    /// Shorter keys are not looked for in answers: they are placeholders such as "sample", which ordinary text contains.
    /// </summary>
    public const int MinRecognizableKeyBytes = 16;

    private const byte FirstVisible = 0x21;
    private const byte LastVisible = 0x7E;

    private readonly Lock _gate = new();
    private readonly string _text;
    private readonly int _keyStart;
    private GCHandle _pin;
    private bool _wiped;

    private AuthHeaderText(string text, int keyStart, GCHandle pin)
    {
        _text = text;
        _keyStart = keyStart;
        _pin = pin;
    }

    /// <summary>Builds "scheme key", or the bare key when the header has no scheme.</summary>
    /// <exception cref="FormatException">
    /// The key is empty, too long, or holds a byte that is not a visible ASCII character. Such a byte could end the header
    /// line and start another one.
    /// </exception>
    public static AuthHeaderText Create(AuthHeader header, ReadOnlySpan<byte> key)
    {
        if (key.Length is 0 or > MaxKeyBytes || key.ContainsAnyExceptInRange(FirstVisible, LastVisible))
        {
            throw new FormatException("A key must be 1 to 4096 visible ASCII characters without spaces");
        }

        var prefix = header.Scheme is null ? "" : header.Scheme + " ";
        var text = new string('\0', prefix.Length + key.Length);
        var pin = GCHandle.Alloc(text, GCHandleType.Pinned);
        var characters = new Span<char>((char*)pin.AddrOfPinnedObject(), text.Length);
        prefix.CopyTo(characters);
        for (var index = 0; index < key.Length; index++)
        {
            characters[prefix.Length + index] = (char)key[index];
        }

        return new AuthHeaderText(text, prefix.Length, pin);
    }

    /// <summary>Adds the header to a request. Returns false, and adds nothing, once the value was wiped.</summary>
    public bool TryAddTo(HttpRequestMessage request, string headerName)
    {
        lock (_gate)
        {
            // Without validation, because validating would parse the value into new text objects.
            return !_wiped && request.Headers.TryAddWithoutValidation(headerName, _text);
        }
    }

    /// <summary>
    /// True when <paramref name="text"/> contains the key, with or without its scheme. Also true once the value was wiped,
    /// because then nobody can tell.
    /// </summary>
    public bool MayBeIn(ReadOnlySpan<byte> text)
    {
        lock (_gate)
        {
            if (_wiped)
            {
                return true;
            }

            var key = _text.AsSpan(_keyStart);
            if (key.Length < MinRecognizableKeyBytes)
            {
                return false;
            }

            // Compares in place, so the search leaves no further copy of the key.
            var first = (byte)key[0];
            for (var at = text.IndexOf(first); at >= 0 && text.Length - at >= key.Length; at = text.IndexOf(first))
            {
                if (Ascii.Equals(text.Slice(at, key.Length), key))
                {
                    return true;
                }

                text = text[(at + 1)..];
            }

            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_wiped)
            {
                return;
            }

            new Span<char>((char*)_pin.AddrOfPinnedObject(), _text.Length).Clear();
            _pin.Free();
            _wiped = true;
        }
    }
}
