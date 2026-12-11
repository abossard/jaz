using System.Collections.ObjectModel;

namespace Jaz;

public sealed class JazThread
{
    private readonly List<JazMessage> _messages = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _steps;

    public bool IsOpen { get; internal set; }

    public int Steps => Volatile.Read(ref _steps);

    public IReadOnlyList<JazMessage> Messages => _messages.AsReadOnly();

    public object? State { get; internal set; }

    internal ReplExecutionMode? ExecutionMode { get; private set; }

    internal IProtocol? Protocol { get; private set; }

    internal IRepl? Repl { get; private set; }

    internal SubinvokeBinding? Subinvoke { get; set; }

    internal bool BindsSubinvoke { get; private set; }

    internal void Enter(ReplExecutionMode mode)
    {
        if (!_gate.Wait(0))
        {
            throw new InvalidOperationException("A JazThread cannot serve concurrent invocations.");
        }

        if (ExecutionMode is not null && ExecutionMode != mode)
        {
            _gate.Release();
            throw new InvalidOperationException("A JazThread cannot mix synchronous and asynchronous invocation modes.");
        }

        ExecutionMode = mode;
    }

    internal void Exit() => _gate.Release();

    internal void Open(
        object? state,
        IRepl repl,
        IProtocol protocol,
        IEnumerable<JazMessage> messages,
        SubinvokeBinding? subinvoke)
    {
        State = state;
        Repl = repl;
        Protocol = protocol;
        Subinvoke = subinvoke;
        BindsSubinvoke = subinvoke is not null;
        IsOpen = true;
        _messages.AddRange(messages);
    }

    internal void AddMessage(JazMessage message) => _messages.Add(message);

    internal void ReplaceMessages(IReadOnlyList<JazMessage> messages)
    {
        _messages.Clear();
        _messages.AddRange(messages);
    }

    internal int NextStep() => Interlocked.Increment(ref _steps) - 1;

    public void ResetConversation()
    {
        _messages.Clear();
    }
}
