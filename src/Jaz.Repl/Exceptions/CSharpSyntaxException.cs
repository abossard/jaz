namespace Jaz;

public sealed class CSharpSyntaxException : JazException
{
    public CSharpSyntaxException(
        string message,
        int position = 0,
        int line = 1,
        int column = 1)
        : base($"{message} (line {line}, column {column})")
    {
        Position = position;
        Line = line;
        Column = column;
    }

    public int Position { get; }

    public int Line { get; }

    public int Column { get; }
}
