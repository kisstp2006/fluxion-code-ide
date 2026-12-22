// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;

namespace Fluxion.Code.Terminal;

/// <summary>Takes a program's output apart into characters and the sequences that move the caret, erase and colour. It may be cut anywhere.</summary>
internal sealed class TerminalReader(TerminalScreen screen)
{
    private const char Escape = '\e', Bell = '\a';
    private const int MostNumbers = 32, MostNumber = 1 << 20, LongestText = 4096;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly int[] _numbers = new int[MostNumbers];
    private readonly StringBuilder _text = new();
    private char[] _characters = new char[4096];
    private State _state;
    private int _count;
    private char _mark, _between;
    private char _high;

    private enum State { Text, Escaped, Sequence, SystemText, SystemTextEnd, Ignored, IgnoredEnd, Charset }

    public void Read(ReadOnlySpan<byte> output)
    {
        var most = Encoding.UTF8.GetMaxCharCount(output.Length);
        if (_characters.Length < most) _characters = new char[most];
        var length = _decoder.GetChars(output, _characters, flush: false);
        foreach (var character in _characters.AsSpan(0, length)) Take(character);
    }

    private void Take(char character)
    {
        // These end whatever was begun.
        if (character is '\x18' or '\x1A')
        {
            _state = State.Text;
            return;
        }

        switch (_state)
        {
            case State.Text when character >= ' ' && character != '\x7F': Put(character); break;
            case State.Text: Control(character); break;
            case State.Escaped: TakeEscaped(character); break;
            case State.Sequence: TakeSequence(character); break;
            case State.Charset:
                if (_mark == '(') screen.DrawsLines = character == '0';
                _state = State.Text;
                break;
            case State.SystemText when character is Bell or '\x9C': EndSystemText(); break;
            case State.SystemText when character == Escape: _state = State.SystemTextEnd; break;
            case State.SystemText:
                if (_text.Length < LongestText) _text.Append(character);
                break;
            case State.SystemTextEnd:
                EndSystemText();
                if (character != '\\') Take(character);
                break;
            case State.Ignored:
                if (character == Escape) _state = State.IgnoredEnd;
                break;
            case State.IgnoredEnd: _state = character == '\\' ? State.Text : State.Ignored; break;
        }
    }

    private void Put(char character)
    {
        if (char.IsHighSurrogate(character))
        {
            _high = character;
            return;
        }

        if (char.IsLowSurrogate(character))
        {
            if (Rune.TryCreate(_high, character, out var pair)) screen.Put(pair);
        }
        else screen.Put(new Rune(character));
    }

    private void Control(char character)
    {
        switch (character)
        {
            case Escape: _state = State.Escaped; break;
            case '\r': screen.MoveTo(0, screen.Row); break;
            case '\n' or '\v' or '\f': screen.LineFeed(); break;
            case '\b': screen.MoveTo(screen.Column - 1, screen.Row); break;
            case '\t': screen.Tab(1); break;
        }
    }

    private void TakeEscaped(char character)
    {
        _state = State.Text;
        switch (character)
        {
            case '[':
                (_state, _count, _mark, _between) = (State.Sequence, 1, '\0', '\0');
                _numbers[0] = 0;
                break;
            case ']':
                _text.Clear();
                _state = State.SystemText;
                break;
            case 'P' or 'X' or '^' or '_': _state = State.Ignored; break;
            case '(' or ')' or '*' or '+' or '#' or '%' or ' ': (_mark, _state) = (character, State.Charset); break;
            case '7': screen.SaveCaret(); break;
            case '8': screen.RestoreCaret(); break;
            case 'D': screen.LineFeed(); break;
            case 'E':
                screen.MoveTo(0, screen.Row);
                screen.LineFeed();
                break;
            case 'M': screen.ReverseLineFeed(); break;
            case 'c': screen.Reset(); break;
        }
    }

    private void TakeSequence(char character)
    {
        switch (character)
        {
            case >= '0' and <= '9':
                if (_count <= MostNumbers) _numbers[_count - 1] = Math.Min(_numbers[_count - 1] * 10 + character - '0', MostNumber);
                break;
            case ';' or ':':
                if (_count < MostNumbers) _numbers[_count++] = 0;
                break;
            case >= '<' and <= '?': _mark = character; break;
            case >= ' ' and <= '/': _between = character; break;
            case >= '@' and <= '~':
                _state = State.Text;
                if (_between == '\0') Perform(character);
                else if (_between == '!' && character == 'p') screen.Reset();
                break;
            case Escape: _state = State.Escaped; break;
            // A control inside of one is done, and the sequence goes on.
            default: Control(character); break;
        }
    }

    private int Number(int index = 0) => index < _count ? _numbers[index] : 0;
    private int Times(int index = 0) => Math.Max(1, Number(index));

    private void Perform(char final)
    {
        if (_mark == '?' && final is 'h' or 'l')
        {
            if (_mark == '?') for (var index = 0; index < _count; index++) SetMode(_numbers[index], final == 'h');
            return;
        }

        if (_mark != '\0')
        {
            // Who asks which terminal this is waits for an answer.
            if (_mark == '>' && final == 'c') screen.Answer?.Invoke("\e[>0;10;1c");
            return;
        }

        switch (final)
        {
            case 'A': screen.MoveBy(0, -Times()); break;
            case 'B' or 'e': screen.MoveBy(0, Times()); break;
            case 'C' or 'a': screen.MoveBy(Times(), 0); break;
            case 'D': screen.MoveBy(-Times(), 0); break;
            case 'E': screen.MoveBy(-screen.Column, Times()); break;
            case 'F': screen.MoveBy(-screen.Column, -Times()); break;
            case 'G' or '`': screen.MoveTo(Times() - 1, screen.Row); break;
            case 'H' or 'f': screen.MoveTo(Times(1) - 1, Times() - 1); break;
            case 'd': screen.MoveTo(screen.Column, Times() - 1); break;
            case 'I': screen.Tab(Times()); break;
            case 'Z': screen.Tab(-Times()); break;
            case 'J': screen.EraseScreen(Number()); break;
            case 'K': screen.EraseLine(Number()); break;
            case 'L': screen.InsertRows(Times()); break;
            case 'M': screen.DeleteRows(Times()); break;
            case '@': screen.InsertCells(Times()); break;
            case 'P': screen.DeleteCells(Times()); break;
            case 'X': screen.EraseCells(Times()); break;
            case 'S': screen.Scroll(Times()); break;
            case 'T': screen.Scroll(-Times()); break;
            case 'r': screen.SetScrolledPart(Times() - 1, Number(1) == 0 ? screen.Rows - 1 : Number(1) - 1); break;
            case 's': screen.SaveCaret(); break;
            case 'u': screen.RestoreCaret(); break;
            case 'm': SetPen(); break;
            case 'c': screen.Answer?.Invoke("\e[?62;22c"); break;
            case 'n' when Number() == 5: screen.Answer?.Invoke("\e[0n"); break;
            case 'n' when Number() == 6: screen.Answer?.Invoke($"\e[{screen.Row + 1};{screen.Column + 1}R"); break;
        }
    }

    private void SetMode(int mode, bool on)
    {
        switch (mode)
        {
            case 1: screen.SendsApplicationKeys = on; break;
            case 7: screen.Wraps = on; break;
            case 25: screen.IsCaretShown = on; break;
            case 47 or 1047 or 1049: screen.UseOwnScreen(on); break;
            case 1000: screen.Mouse = on ? MouseReports.Presses : MouseReports.None; break;
            case 1002: screen.Mouse = on ? MouseReports.Drags : MouseReports.None; break;
            case 1003: screen.Mouse = on ? MouseReports.Moves : MouseReports.None; break;
            case 2004: screen.BracketsPastes = on; break;
        }
    }

    private void SetPen()
    {
        ref var pen = ref screen.Pen;
        for (var index = 0; index < _count; index++)
        {
            var number = _numbers[index];
            switch (number)
            {
                case 0: pen = default; break;
                case 1: pen.Style |= CellStyle.Bold; break;
                case 2: pen.Style |= CellStyle.Dim; break;
                case 3: pen.Style |= CellStyle.Italic; break;
                case 4 or 21: pen.Style |= CellStyle.Underline; break;
                case 7: pen.Style |= CellStyle.Inverse; break;
                case 8: pen.Style |= CellStyle.Hidden; break;
                case 9: pen.Style |= CellStyle.Struck; break;
                case 22: pen.Style &= ~(CellStyle.Bold | CellStyle.Dim); break;
                case 23: pen.Style &= ~CellStyle.Italic; break;
                case 24: pen.Style &= ~CellStyle.Underline; break;
                case 27: pen.Style &= ~CellStyle.Inverse; break;
                case 28: pen.Style &= ~CellStyle.Hidden; break;
                case 29: pen.Style &= ~CellStyle.Struck; break;
                case >= 30 and <= 37: pen.Ink = CellColor.Indexed(number - 30); break;
                case 38: pen.Ink = ReadColor(ref index) ?? pen.Ink; break;
                case 39: pen.Ink = default; break;
                case >= 40 and <= 47: pen.Ground = CellColor.Indexed(number - 40); break;
                case 48: pen.Ground = ReadColor(ref index) ?? pen.Ground; break;
                case 49: pen.Ground = default; break;
                case >= 90 and <= 97: pen.Ink = CellColor.Indexed(number - 90 + 8); break;
                case >= 100 and <= 107: pen.Ground = CellColor.Indexed(number - 100 + 8); break;
            }
        }
    }

    /// <summary>One of the palette (5;n), or any (2;r;g;b).</summary>
    private CellColor? ReadColor(ref int index)
    {
        switch (Number(index + 1))
        {
            case 5:
                index += 2;
                return CellColor.Indexed(Number(index));
            case 2:
                index += 4;
                return CellColor.Rgb(Number(index - 2), Number(index - 1), Number(index));
            default:
                return null;
        }
    }

    private void EndSystemText()
    {
        _state = State.Text;
        var text = _text.ToString();
        // A program may name its window. It is not let write to the clipboard.
        if (text.StartsWith("0;", StringComparison.Ordinal) || text.StartsWith("2;", StringComparison.Ordinal)) screen.Title = text[2..];
    }
}
