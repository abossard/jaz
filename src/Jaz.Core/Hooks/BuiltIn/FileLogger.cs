using System.Text;

namespace Jaz;

public sealed class FileLogger : Hook
{
    private readonly string _path;
    private readonly Lock _sync = new();

    public FileLogger(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public override IEnumerable<HookEffect> OnAny(HookEvent @event)
    {
        lock (_sync)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, HookFormatter.Format(@event) + Environment.NewLine, Encoding.UTF8);
        }

        return Array.Empty<HookEffect>();
    }
}
