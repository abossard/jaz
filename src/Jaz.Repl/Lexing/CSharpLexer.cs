using System.Globalization;
using System.Text;

namespace Jaz.Repl.Lexing;

internal readonly record struct SourceSpan(int Position, int Length, int Line, int Column)
{
    public static SourceSpan Empty => new(0, 0, 1, 1);

    public SourceSpan ExtendTo(SourceSpan other) =>
        new(Position, Math.Max(Position + Length, other.Position + other.Length) - Position, Line, Column);
}

internal enum TokenKind
{
    End,
    Identifier,
    Integer,
    LongInteger,
    Double,
    Decimal,
    Character,
    String,
    VerbatimString,
    InterpolatedString,
    RawString,
    Operator,
    Punctuation
}

internal sealed record Token(
    TokenKind Kind,
    string Text,
    object? Value,
    SourceSpan Span);

internal sealed class CSharpLexer
{
    private readonly string _source;
    private int _position;
    private int _line = 1;
    private int _column = 1;

    public CSharpLexer(string source) => _source = source ?? throw new ArgumentNullException(nameof(source));

    public IReadOnlyList<Token> Lex()
    {
        List<Token> tokens = [];
        while (true)
        {
            SkipTrivia();
            if (_position >= _source.Length)
            {
                tokens.Add(new Token(
                    TokenKind.End,
                    string.Empty,
                    null,
                    new SourceSpan(_position, 0, _line, _column)));
                return tokens;
            }

            tokens.Add(LexToken());
        }
    }

    private Token LexToken()
    {
        char current = Current();
        if (current == '@' && Peek(1) == '"')
        {
            return LexString(verbatim: true, interpolated: false, prefixLength: 1);
        }

        if (current == '$')
        {
            if (Peek(1) == '@' && Peek(2) == '"')
            {
                return LexString(verbatim: true, interpolated: true, prefixLength: 2);
            }

            if (Peek(1) == '"' && Peek(2) == '"' && Peek(3) == '"')
            {
                return LexRawString(interpolated: true);
            }

            if (Peek(1) == '"')
            {
                return LexString(verbatim: false, interpolated: true, prefixLength: 1);
            }
        }

        if (current == '@' && Peek(1) == '$' && Peek(2) == '"')
        {
            return LexString(verbatim: true, interpolated: true, prefixLength: 2);
        }

        if (current == '"' && Peek(1) == '"' && Peek(2) == '"')
        {
            return LexRawString(interpolated: false);
        }

        if (current == '"')
        {
            return LexString(verbatim: false, interpolated: false, prefixLength: 0);
        }

        if (current == '\'')
        {
            return LexCharacter();
        }

        if (char.IsLetter(current) || current == '_')
        {
            return LexIdentifier();
        }

        if (char.IsDigit(current) ||
            (current == '.' && char.IsDigit(Peek(1))))
        {
            return LexNumber();
        }

        return LexOperatorOrPunctuation();
    }

    private Token LexIdentifier()
    {
        int start = _position;
        int line = _line;
        int column = _column;
        Advance();
        while (char.IsLetterOrDigit(Current()) || Current() == '_')
        {
            Advance();
        }

        string text = _source[start.._position];
        return new Token(TokenKind.Identifier, text, text, new SourceSpan(start, _position - start, line, column));
    }

    private Token LexNumber()
    {
        int start = _position;
        int line = _line;
        int column = _column;
        bool integer = true;
        bool hexadecimal = false;
        if (Current() == '0' && (Peek(1) == 'x' || Peek(1) == 'X'))
        {
            hexadecimal = true;
            Advance();
            Advance();
            while (IsHexDigit(Current()) || Current() == '_')
            {
                Advance();
            }
        }
        else if (Current() == '0' && (Peek(1) == 'b' || Peek(1) == 'B'))
        {
            Advance();
            Advance();
            while (Current() is '0' or '1' or '_')
            {
                Advance();
            }
        }
        else
        {
            while (char.IsDigit(Current()) || Current() == '_')
            {
                Advance();
            }

            if (Current() == '.' && Peek(1) != '.')
            {
                integer = false;
                Advance();
                while (char.IsDigit(Current()) || Current() == '_')
                {
                    Advance();
                }
            }

            if (Current() is 'e' or 'E')
            {
                integer = false;
                Advance();
                if (Current() is '+' or '-')
                {
                    Advance();
                }

                while (char.IsDigit(Current()) || Current() == '_')
                {
                    Advance();
                }
            }
        }

        string suffix = string.Empty;
        if (Current() is 'm' or 'M')
        {
            integer = false;
            suffix = "m";
            Advance();
        }
        else if (Current() is 'd' or 'D' or 'f' or 'F')
        {
            integer = false;
            suffix = Current().ToString(CultureInfo.InvariantCulture);
            Advance();
        }
        else if (integer && Current() is 'l' or 'L' or 'u' or 'U')
        {
            suffix = Current().ToString(CultureInfo.InvariantCulture).ToLowerInvariant();
            Advance();
            if (Current() is 'l' or 'L' or 'u' or 'U')
            {
                suffix += Current().ToString(CultureInfo.InvariantCulture).ToLowerInvariant();
                Advance();
            }
        }

        string text = _source[start.._position];
        string digits = text;
        digits = digits.Replace("_", string.Empty, StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(suffix))
        {
            int suffixLength = suffix.Length;
            digits = digits[..^suffixLength];
        }

        SourceSpan span = new(start, _position - start, line, column);
        try
        {
            if (suffix.Equals("m", StringComparison.Ordinal))
            {
                return new Token(
                    TokenKind.Decimal,
                    text,
                    decimal.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture),
                    span);
            }

            if (!integer || suffix is "d" or "D" or "f" or "F")
            {
                return new Token(
                    TokenKind.Double,
                    text,
                    double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture),
                    span);
            }

            if (hexadecimal)
            {
                ulong hex = Convert.ToUInt64(digits[2..], 16);
                object value = hex <= int.MaxValue ? checked((int)hex) : checked((long)hex);
                return new Token(value is long ? TokenKind.LongInteger : TokenKind.Integer, text, value, span);
            }

            if (_source[start] == '0' && digits.Length > 2 &&
                (digits[1] == 'b' || digits[1] == 'B'))
            {
                ulong binary = Convert.ToUInt64(digits[2..], 2);
                object value = binary <= int.MaxValue ? checked((int)binary) : checked((long)binary);
                return new Token(value is long ? TokenKind.LongInteger : TokenKind.Integer, text, value, span);
            }

            decimal parsed = decimal.Parse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (suffix.Contains('l', StringComparison.Ordinal) || parsed > int.MaxValue || parsed < int.MinValue)
            {
                return new Token(TokenKind.LongInteger, text, checked((long)parsed), span);
            }

            return new Token(TokenKind.Integer, text, checked((int)parsed), span);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            throw Error("The numeric literal is out of range.", span);
        }
    }

    private Token LexCharacter()
    {
        int start = _position;
        int line = _line;
        int column = _column;
        Advance();
        char value = ReadEscapedCharacter();
        if (Current() != '\'')
        {
            throw Error("The character literal must contain one character.", CurrentSpan(start, line, column));
        }

        Advance();
        return new Token(
            TokenKind.Character,
            _source[start.._position],
            value,
            new SourceSpan(start, _position - start, line, column));
    }

    private Token LexString(bool verbatim, bool interpolated, int prefixLength)
    {
        if (interpolated)
        {
            return ReadInterpolatedString(verbatim, prefixLength);
        }

        int start = _position;
        int line = _line;
        int column = _column;
        for (int index = 0; index < prefixLength; index++)
        {
            Advance();
        }

        Advance();
        StringBuilder content = new();
        while (_position < _source.Length)
        {
            char current = Current();
            if (verbatim && current == '"' && Peek(1) == '"')
            {
                content.Append('"');
                Advance();
                Advance();
                continue;
            }

            if (current == '"')
            {
                Advance();
                string text = _source[start.._position];
                string value = content.ToString();
                TokenKind kind = interpolated
                    ? TokenKind.InterpolatedString
                    : verbatim
                        ? TokenKind.VerbatimString
                        : TokenKind.String;
                return new Token(
                    kind,
                    value,
                    interpolated ? value : value,
                    new SourceSpan(start, text.Length, line, column));
            }

            if (!verbatim && current == '\\')
            {
                Advance();
                content.Append(ReadEscapeAfterSlash());
                continue;
            }

            content.Append(current);
            Advance();
        }

        throw Error("The string literal is not closed.", CurrentSpan(start, line, column));
    }

    private Token ReadInterpolatedString(bool verbatim, int prefixLength)
    {
        int start = _position;
        int line = _line;
        int column = _column;
        for (int index = 0; index < prefixLength; index++)
        {
            Advance();
        }

        Advance();
        StringBuilder content = new();
        while (_position < _source.Length)
        {
            char current = Current();
            if (verbatim && current == '"' && Peek(1) == '"')
            {
                content.Append('"');
                Advance();
                Advance();
                continue;
            }

            if (current == '"')
            {
                Advance();
                return new Token(
                    TokenKind.InterpolatedString,
                    content.ToString(),
                    content.ToString(),
                    new SourceSpan(start, _position - start, line, column));
            }

            if (!verbatim && current == '\\')
            {
                Advance();
                content.Append(ReadEscapeAfterSlash());
                continue;
            }

            if (current == '{')
            {
                content.Append(current);
                Advance();
                if (Current() == '{')
                {
                    content.Append(Current());
                    Advance();
                    continue;
                }

                ReadInterpolationExpression(content);
                continue;
            }

            if (current == '}')
            {
                content.Append(current);
                Advance();
                if (Current() == '}')
                {
                    content.Append(Current());
                    Advance();
                }

                continue;
            }

            content.Append(current);
            Advance();
        }

        throw Error("The interpolated string literal is not closed.", CurrentSpan(start, line, column));
    }

    private void ReadInterpolationExpression(StringBuilder content)
    {
        int depth = 0;
        while (_position < _source.Length)
        {
            char current = Current();
            if (current == '@' && Peek(1) == '"')
            {
                ReadNestedVerbatimString(content);
                continue;
            }

            if (current == '"' && Peek(1) == '"' && Peek(2) == '"')
            {
                ReadNestedRawString(content);
                continue;
            }

            if (current == '"')
            {
                ReadNestedString(content);
                continue;
            }

            if (current == '\'')
            {
                ReadNestedCharacter(content);
                continue;
            }

            content.Append(current);
            Advance();
            if (current == '{')
            {
                depth++;
            }
            else if (current == '}')
            {
                if (depth == 0)
                {
                    return;
                }

                depth--;
            }
        }

        throw Error("The interpolation expression is not closed.", CurrentSpan(_position, _line, _column));
    }

    private void ReadNestedString(StringBuilder content)
    {
        content.Append(Current());
        Advance();
        while (_position < _source.Length)
        {
            char current = Current();
            content.Append(current);
            Advance();
            if (current == '\\' && _position < _source.Length)
            {
                content.Append(Current());
                Advance();
            }
            else if (current == '"')
            {
                return;
            }
        }
    }

    private void ReadNestedVerbatimString(StringBuilder content)
    {
        content.Append(Current());
        Advance();
        content.Append(Current());
        Advance();
        while (_position < _source.Length)
        {
            char current = Current();
            content.Append(current);
            Advance();
            if (current != '"')
            {
                continue;
            }

            if (Current() == '"')
            {
                content.Append(Current());
                Advance();
                continue;
            }

            return;
        }
    }

    private void ReadNestedCharacter(StringBuilder content)
    {
        content.Append(Current());
        Advance();
        while (_position < _source.Length)
        {
            char current = Current();
            content.Append(current);
            Advance();
            if (current == '\\' && _position < _source.Length)
            {
                content.Append(Current());
                Advance();
            }
            else if (current == '\'')
            {
                return;
            }
        }
    }

    private void ReadNestedRawString(StringBuilder content)
    {
        int quotes = 0;
        while (Current() == '"')
        {
            content.Append(Current());
            Advance();
            quotes++;
        }

        string delimiter = new('"', quotes);
        while (_position < _source.Length)
        {
            int remaining = _source.Length - _position;
            if (remaining >= delimiter.Length &&
                _source.AsSpan(_position, delimiter.Length).SequenceEqual(delimiter))
            {
                content.Append(delimiter);
                _position += delimiter.Length;
                _column += delimiter.Length;
                return;
            }

            content.Append(Current());
            Advance();
        }
    }

    private Token LexRawString(bool interpolated)
    {
        int start = _position;
        int line = _line;
        int column = _column;
        if (interpolated)
        {
            Advance();
        }

        int quotes = 0;
        while (Current() == '"')
        {
            quotes++;
            Advance();
        }

        string delimiter = new('"', quotes);
        int contentStart = _position;
        int close = FindRawDelimiter(delimiter);
        if (close < 0)
        {
            throw Error("The raw string literal is not closed.", CurrentSpan(start, line, column));
        }

        string content = _source[contentStart..close];
        while (_position < close)
        {
            Advance();
        }

        for (int index = 0; index < quotes; index++)
        {
            Advance();
        }

        if (content.StartsWith("\r\n", StringComparison.Ordinal))
        {
            content = content[2..];
        }
        else if (content.StartsWith('\n'))
        {
            content = content[1..];
        }

        int newline = content.LastIndexOf('\n');
        if (newline >= 0)
        {
            string trailing = content[(newline + 1)..];
            if (string.IsNullOrWhiteSpace(trailing))
            {
                content = content[..newline];
            }
        }

        return new Token(
            interpolated ? TokenKind.InterpolatedString : TokenKind.RawString,
            content,
            content,
            new SourceSpan(start, _position - start, line, column));
    }

    private int FindRawDelimiter(string delimiter)
    {
        for (int index = _position; index <= _source.Length - delimiter.Length; index++)
        {
            if (_source.AsSpan(index, delimiter.Length).SequenceEqual(delimiter))
            {
                return index;
            }
        }

        return -1;
    }

    private Token LexOperatorOrPunctuation()
    {
        int start = _position;
        int line = _line;
        int column = _column;
        string[] operators =
        [
            ">>>", "??=", "=>", "++", "--", "+=", "-=", "*=", "/=", "%=",
            "??", "?.", "==", "!=", "<=", ">=", "&&", "||", "<<", ">>", ".."
        ];
        foreach (string candidate in operators)
        {
            if (_source.AsSpan(_position).StartsWith(candidate, StringComparison.Ordinal))
            {
                _position += candidate.Length;
                _column += candidate.Length;
                return new Token(
                    TokenKind.Operator,
                    candidate,
                    null,
                    new SourceSpan(start, candidate.Length, line, column));
            }
        }

        char value = Current();
        if ("(){}[];,.:?+-*/%!~<>=&|^".Contains(value, StringComparison.Ordinal))
        {
            Advance();
            TokenKind kind = value is '+' or '-' or '*' or '/' or '%' or '!' or '~' or '<'
                or '>' or '=' or '&' or '|' or '^' or '?' or ':'
                ? TokenKind.Operator
                : TokenKind.Punctuation;
            return new Token(kind, value.ToString(), null, new SourceSpan(start, 1, line, column));
        }

        throw Error($"The character '{value}' is not allowed.", CurrentSpan(start, line, column));
    }

    private char ReadEscapedCharacter()
    {
        if (_position >= _source.Length)
        {
            return '\0';
        }

        char value = Current();
        Advance();
        if (value != '\\')
        {
            return value;
        }

        return ReadEscapeAfterSlash();
    }

    private char ReadEscapeAfterSlash()
    {
        char escape = Current();
        Advance();
        return escape switch
        {
            '\\' => '\\',
            '"' => '"',
            '\'' => '\'',
            '0' => '\0',
            'a' => '\a',
            'b' => '\b',
            'f' => '\f',
            'n' => '\n',
            'r' => '\r',
            't' => '\t',
            'v' => '\v',
            'u' => ReadUnicodeEscape(4),
            'x' => ReadUnicodeEscape(2),
            'U' => ReadUnicodeEscape(8),
            _ => throw Error("The escape sequence is not supported.", CurrentSpan(_position - 2, _line, _column - 2))
        };
    }

    private char ReadUnicodeEscape(int maximumDigits)
    {
        int length = 0;
        while (length < maximumDigits && IsHexDigit(Current()))
        {
            length++;
            Advance();
        }

        if (length == 0)
        {
            throw Error("The Unicode escape is not valid.", CurrentSpan(_position, _line, _column));
        }

        int start = _position - length;
        int value = Convert.ToInt32(_source[start.._position], 16);
        if (value > char.MaxValue)
        {
            throw Error("The Unicode escape is outside the character range.", CurrentSpan(start, _line, _column - length));
        }

        return (char)value;
    }

    private void SkipTrivia()
    {
        while (_position < _source.Length)
        {
            if (char.IsWhiteSpace(Current()))
            {
                Advance();
                continue;
            }

            if (Current() == '/' && Peek(1) == '/')
            {
                Advance();
                Advance();
                while (_position < _source.Length && Current() is not '\r' and not '\n')
                {
                    Advance();
                }

                continue;
            }

            if (Current() == '/' && Peek(1) == '*')
            {
                int start = _position;
                int line = _line;
                int column = _column;
                Advance();
                Advance();
                while (_position < _source.Length &&
                       !(Current() == '*' && Peek(1) == '/'))
                {
                    Advance();
                }

                if (_position >= _source.Length)
                {
                    throw Error("The comment is not closed.", new SourceSpan(start, 2, line, column));
                }

                Advance();
                Advance();
                continue;
            }

            return;
        }
    }

    private char Current() => Peek(0);

    private char Peek(int offset) =>
        _position + offset < _source.Length ? _source[_position + offset] : '\0';

    private void Advance()
    {
        if (_position >= _source.Length)
        {
            return;
        }

        if (_source[_position] == '\r')
        {
            _position++;
            if (_position < _source.Length && _source[_position] == '\n')
            {
                _position++;
            }

            _line++;
            _column = 1;
            return;
        }

        if (_source[_position] == '\n')
        {
            _position++;
            _line++;
            _column = 1;
            return;
        }

        _position++;
        _column++;
    }

    private static bool IsHexDigit(char value) =>
        char.IsDigit(value) || value is >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private CSharpSyntaxException Error(string message, SourceSpan span) =>
        new(message, span.Position, span.Line, span.Column);

    private static SourceSpan CurrentSpan(int start, int line, int column) =>
        new(start, 1, line, column);
}
