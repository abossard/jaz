namespace Jaz;

public abstract record ExecResult;

public abstract record TerminalExecResult : ExecResult;

public sealed record Continue(string Output, Exception? Exception = null) : ExecResult;

public sealed record Return(object? Value) : TerminalExecResult;

public sealed record Raise(Exception Exception) : TerminalExecResult;
