using System.Text;

namespace Jaz.Repl.Runtime;

internal static class AsyncLocalConsole
{
    private static readonly Lock Sync = new();
    private static readonly TextWriter OriginalOut = Console.Out;
    private static readonly TextWriter OriginalError = Console.Error;
    private static readonly AsyncLocal<ConsoleCapture?> Current = new();
    private static bool _installed;

    public static ConsoleCapture Begin()
    {
        Install();
        ConsoleCapture? previous = Current.Value;
        ConsoleCapture capture = new(previous);
        Current.Value = capture;
        return capture;
    }

    internal static void WriteOutput(ReadOnlySpan<char> value)
    {
        if (Current.Value is { } capture)
        {
            capture.WriteOutput(value);
        }
        else
        {
            OriginalOut.Write(value);
        }
    }

    internal static void WriteError(ReadOnlySpan<char> value)
    {
        if (Current.Value is { } capture)
        {
            capture.WriteError(value);
        }
        else
        {
            OriginalError.Write(value);
        }
    }

    internal static void Restore(ConsoleCapture capture) =>
        Current.Value = capture.Previous;

    private static void Install()
    {
        lock (Sync)
        {
            if (_installed)
            {
                return;
            }

            Console.SetOut(new RoutingTextWriter(isError: false));
            Console.SetError(new RoutingTextWriter(isError: true));
            _installed = true;
        }
    }
}

internal sealed class ConsoleCapture : IDisposable
{
    private readonly CapturedText _output = new();
    private readonly CapturedText _error = new();
    private bool _disposed;

    public ConsoleCapture(ConsoleCapture? previous) => Previous = previous;

    public ConsoleCapture? Previous { get; }

    public bool HasOutput => _output.Length > 0;

    public string Output => _output.ToString();

    public string Error => _error.ToString();

    public void WriteOutput(ReadOnlySpan<char> value) => _output.Append(value);

    public void WriteError(ReadOnlySpan<char> value) => _error.Append(value);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        AsyncLocalConsole.Restore(this);
    }
}

internal sealed class RoutingTextWriter : TextWriter
{
    private readonly bool _isError;

    public RoutingTextWriter(bool isError) => _isError = isError;

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        if (_isError)
        {
            AsyncLocalConsole.WriteError([value]);
        }
        else
        {
            AsyncLocalConsole.WriteOutput([value]);
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
        {
            return;
        }

        if (_isError)
        {
            AsyncLocalConsole.WriteError(value.AsSpan());
        }
        else
        {
            AsyncLocalConsole.WriteOutput(value.AsSpan());
        }
    }

    public override void Write(ReadOnlySpan<char> buffer)
    {
        if (_isError)
        {
            AsyncLocalConsole.WriteError(buffer);
        }
        else
        {
            AsyncLocalConsole.WriteOutput(buffer);
        }
    }
}

internal sealed class CapturedText
{
    private readonly StringBuilder _builder = new();
    private readonly Lock _sync = new();

    public int Length
    {
        get
        {
            lock (_sync)
            {
                return _builder.Length;
            }
        }
    }

    public void Append(ReadOnlySpan<char> value)
    {
        lock (_sync)
        {
            _builder.Append(value);
        }
    }

    public override string ToString()
    {
        lock (_sync)
        {
            return _builder.ToString();
        }
    }
}
