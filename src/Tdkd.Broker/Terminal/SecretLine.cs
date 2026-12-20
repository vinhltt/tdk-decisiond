using System.Security.Cryptography;

namespace Tdkd.Broker.Terminal;

internal enum LineProgress
{
    Open,

    /// <summary>The line is complete.</summary>
    Finished,

    /// <summary>The input ended before anything was typed.</summary>
    Cancelled,
}

/// <summary>A line that is typed without being shown, edited with the keys of the user's terminal.</summary>
/// <remarks>
/// The terminal could assemble the line itself, but it keeps only the start of a long one. On macOS it drops everything
/// after 1024 bytes, the line end included, and then the line never ends.
/// </remarks>
internal sealed class SecretLine(LineKeys keys, int maxBytes) : IDisposable
{
    // Pinned, so that the garbage collector cannot leave a copy behind when it compacts the heap.
    private readonly byte[] _line = GC.AllocateArray<byte>(maxBytes, pinned: true);
    private int _length;

    /// <summary>What comes before this position can no longer be erased.</summary>
    private int _fixed;

    private bool _isTooLong;
    private bool _isNextLiteral;

    public LineProgress Type(byte typed)
    {
        if (_isNextLiteral)
        {
            _isNextLiteral = false;
            Append(typed);
        }
        else if (typed is (byte)'\n' or (byte)'\r')
        {
            return LineProgress.Finished;
        }
        else if (typed == keys.EndOfInput)
        {
            return EndInput();
        }
        else if (typed == keys.Erase)
        {
            _length = StartOfLastCharacter();
        }
        else if (typed == keys.EraseWord)
        {
            EraseWord();
        }
        else if (typed == keys.EraseLine)
        {
            _length = _fixed;
            _isTooLong = false;
        }
        else if (typed == keys.Literal)
        {
            _isNextLiteral = true;
        }
        else if (!keys.Ignored.Contains(typed))
        {
            Append(typed);
        }

        return LineProgress.Open;
    }

    /// <summary>Returns the line in a new pinned buffer that the caller zeroes.</summary>
    /// <exception cref="SecretTooLongException">More was typed than fits.</exception>
    public byte[] ToSecret()
    {
        if (_isTooLong)
        {
            throw new SecretTooLongException(maxBytes);
        }

        var secret = GC.AllocateArray<byte>(_length, pinned: true);
        _line.AsSpan(0, _length).CopyTo(secret);
        return secret;
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(_line);

    /// <summary>As every terminal does it: the key hands over what was typed so far, and ends the input when that is nothing.</summary>
    private LineProgress EndInput()
    {
        if (_length > _fixed)
        {
            _fixed = _length;
            return LineProgress.Open;
        }

        return _length == 0 ? LineProgress.Cancelled : LineProgress.Finished;
    }

    private void Append(byte typed)
    {
        // Reading goes on to the line end, so that the rest of a pasted text does not reach the next program.
        if (_length == _line.Length)
        {
            _isTooLong = true;
            return;
        }

        _line[_length++] = typed;
    }

    /// <summary>A character beyond ASCII has several bytes and goes as a whole.</summary>
    private int StartOfLastCharacter()
    {
        var start = _length;
        while (start > _fixed && (_line[--start] & 0xC0) == 0x80)
        {
        }

        return start;
    }

    /// <summary>Erases the last word and what follows it.</summary>
    private void EraseWord()
    {
        var isInWord = false;
        while (_length > _fixed)
        {
            var start = StartOfLastCharacter();
            var isPartOfWord = _line[start] is (byte)'_' or >= 0x80 || char.IsAsciiLetterOrDigit((char)_line[start]);
            if (isInWord && !isPartOfWord)
            {
                return;
            }

            isInWord |= isPartOfWord;
            _length = start;
        }
    }
}
