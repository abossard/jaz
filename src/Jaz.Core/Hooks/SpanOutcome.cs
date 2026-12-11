namespace Jaz;

public abstract record SpanOutcome;

public sealed record Completed<T>(T Result) : SpanOutcome;

public sealed record Aborted(Exception Exception) : SpanOutcome;

public sealed record Failed(Exception Exception) : SpanOutcome;
