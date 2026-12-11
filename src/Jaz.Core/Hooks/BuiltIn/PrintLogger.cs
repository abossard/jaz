namespace Jaz;

public class PrintLogger : Hook
{
    private readonly TextWriter _writer;
    private readonly Lock _sync = new();

    public PrintLogger(TextWriter? writer = null)
    {
        _writer = writer ?? Console.Out;
    }

    public override IEnumerable<HookEffect> OnAny(HookEvent @event)
    {
        lock (_sync)
        {
            _writer.WriteLine(HookFormatter.Format(@event));
        }

        return Array.Empty<HookEffect>();
    }
}

internal static class HookFormatter
{
    public static string Format(HookEvent @event)
    {
        string detail = @event switch
        {
            LlmQueryEnter value => $"iteration={value.Iteration}",
            LlmQueryRetry value => $"iteration={value.Iteration} attempt={value.Attempt} kind={value.FailureKind}",
            LlmQueryExit value => $"iteration={value.Iteration} outcome={OutcomeName(value.Outcome)}",
            ReplExecEnter value => $"iteration={value.Iteration}",
            ReplExecExit value => $"iteration={value.Iteration} outcome={OutcomeName(value.Outcome)}",
            InvokeExit value => $"outcome={OutcomeName(value.Outcome)}",
            _ => string.Empty
        };
        return $"[{(@event.Timestamp):O}] {@event.InvokeId} depth={@event.Depth} {@event switch
        {
            InvokeEnter => nameof(InvokeEnter),
            InvokeSend => nameof(InvokeSend),
            InvokeComplete => nameof(InvokeComplete),
            InvokeExit => nameof(InvokeExit),
            LlmQueryEnter => nameof(LlmQueryEnter),
            LlmQuerySend => nameof(LlmQuerySend),
            LlmQueryComplete => nameof(LlmQueryComplete),
            LlmQueryRetry => nameof(LlmQueryRetry),
            LlmQueryExit => nameof(LlmQueryExit),
            ReplExecEnter => nameof(ReplExecEnter),
            ReplExecSend => nameof(ReplExecSend),
            ReplExecComplete => nameof(ReplExecComplete),
            ReplExecExit => nameof(ReplExecExit),
            _ => "HookEvent"
        }} {detail}".TrimEnd();
    }

    private static string OutcomeName(SpanOutcome outcome) =>
        outcome switch
        {
            Aborted => "Aborted",
            Failed => "Failed",
            _ => "Completed"
        };
}
