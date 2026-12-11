namespace Jaz;

public sealed class JazStorageException : JazException
{
    public JazStorageException(string path, string message)
        : base($"{message} Path: '{path}'.")
    {
        Path = path;
    }

    public string Path { get; }
}
