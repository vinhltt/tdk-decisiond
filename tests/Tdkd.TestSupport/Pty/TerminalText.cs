using System.Text;

namespace Tdkd.TestSupport.Pty;

/// <summary>
/// Collects what a Windows pseudo console shows. Windows does not pass on what a program printed; it sends commands that draw
/// the same screen, for example "move three columns to the right" for three spaces.
/// </summary>
public sealed class TerminalText
{
    private const char Escape = '\u001b';
    private const char Bell = '\u0007';

    private readonly StringBuilder _text = new();
    private readonly StringBuilder _parameters = new();
    private State _state = State.Text;

    private enum State
    {
        Text,
        AfterEscape,
        Command,
        Title,
        TitleAfterEscape,
        CharacterSet,
    }

    public override string ToString() => _text.ToString();

    public void Add(ReadOnlySpan<char> characters)
    {
        foreach (var character in characters)
        {
            Add(character);
        }
    }

    private void Add(char character)
    {
        switch (_state)
        {
            case State.Text when character == Escape:
                _state = State.AfterEscape;
                break;

            case State.Text:
                _text.Append(character);
                break;

            case State.AfterEscape:
                _parameters.Clear();
                _state = character switch
                {
                    '[' => State.Command,
                    ']' => State.Title,
                    '(' or ')' => State.CharacterSet,
                    _ => State.Text,
                };
                break;

            case State.Command when character is >= '@' and <= '~':
                Run(character);
                _state = State.Text;
                break;

            case State.Command:
                _parameters.Append(character);
                break;

            case State.Title when character == Escape:
                _state = State.TitleAfterEscape;
                break;

            case State.Title when character == Bell:
            case State.TitleAfterEscape:
            case State.CharacterSet:
                _state = State.Text;
                break;
        }
    }

    private void Run(char command)
    {
        const char moveRight = 'C';
        const char moveTo = 'H';
        if (command == moveRight)
        {
            _text.Append(' ', int.TryParse(_parameters.ToString(), out var columns) ? columns : 1);
        }
        else if (command == moveTo && _text.Length > 0 && _text[^1] != '\n')
        {
            _text.Append("\r\n");
        }
    }
}
