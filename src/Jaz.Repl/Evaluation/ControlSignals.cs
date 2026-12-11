namespace Jaz.Repl.Evaluation;

internal abstract class ControlSignal : Exception
{
    protected ControlSignal()
    {
    }
}

internal sealed class ReturnSignal : ControlSignal
{
    public ReturnSignal(object? value) => Value = value;

    public object? Value { get; }
}

internal sealed class RaiseSignal : ControlSignal
{
    public RaiseSignal(Exception exception) =>
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));

    public Exception Exception { get; }
}

internal sealed class BreakSignal : ControlSignal
{
    public static BreakSignal Instance { get; } = new();

    private BreakSignal()
    {
    }
}

internal sealed class ContinueSignal : ControlSignal
{
    public static ContinueSignal Instance { get; } = new();

    private ContinueSignal()
    {
    }
}
