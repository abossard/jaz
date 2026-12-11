namespace Jaz;

public static class AgentExecutionContext
{
    private static readonly AsyncLocal<int> AgentCodeDepth = new();
    private static readonly AsyncLocal<AgentFrame?> CurrentFrame = new();

    public static bool IsAgentCode => AgentCodeDepth.Value > 0;

    internal static string? InvokeId => CurrentFrame.Value?.InvokeId;

    internal static string? ParentInvokeId => CurrentFrame.Value?.ParentInvokeId;

    internal static int Depth => CurrentFrame.Value?.Depth ?? 0;

    internal static int Iteration => CurrentFrame.Value?.Iteration ?? -1;

    internal static IDisposable EnterCode()
    {
        AgentCodeDepth.Value++;
        return new CodeScope();
    }

    internal static IDisposable EnterInvoke(
        string invokeId,
        string? parentInvokeId,
        int depth)
    {
        AgentFrame? prior = CurrentFrame.Value;
        CurrentFrame.Value = new AgentFrame(invokeId, parentInvokeId, depth);
        return new InvokeScope(prior);
    }

    internal static void SetIteration(int iteration)
    {
        AgentFrame frame = CurrentFrame.Value
            ?? throw new InvalidOperationException("No JAZ invocation is active.");
        frame.Iteration = iteration;
    }

    internal static AgentFrameSnapshot Snapshot()
    {
        AgentFrame? frame = CurrentFrame.Value;
        return frame is null
            ? new AgentFrameSnapshot(null, null, 0, -1)
            : new AgentFrameSnapshot(frame.InvokeId, frame.ParentInvokeId, frame.Depth, frame.Iteration);
    }

    private sealed class AgentFrame(string invokeId, string? parentInvokeId, int depth)
    {
        public string InvokeId { get; } = invokeId;

        public string? ParentInvokeId { get; } = parentInvokeId;

        public int Depth { get; } = depth;

        public int Iteration { get; set; }
    }

    internal readonly record struct AgentFrameSnapshot(
        string? InvokeId,
        string? ParentInvokeId,
        int Depth,
        int Iteration);

    private sealed class CodeScope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                AgentCodeDepth.Value--;
            }
        }
    }

    private sealed class InvokeScope(AgentFrame? prior) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                CurrentFrame.Value = prior;
            }
        }
    }
}
