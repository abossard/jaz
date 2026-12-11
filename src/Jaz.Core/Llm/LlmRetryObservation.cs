namespace Jaz;

internal sealed record LlmRetryObservation(
    Exception Exception,
    LlmFailureKind FailureKind,
    int Attempt,
    TimeSpan Delay);

internal static class LlmRetryObserver
{
    private static readonly AsyncLocal<Action<LlmRetryObservation>?> Observer = new();

    public static IDisposable Push(Action<LlmRetryObservation> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        Action<LlmRetryObservation>? prior = Observer.Value;
        Observer.Value = observer;
        return new Scope(prior);
    }

    public static void Publish(LlmRetryObservation observation) => Observer.Value?.Invoke(observation);

    private sealed class Scope(Action<LlmRetryObservation>? prior) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Observer.Value = prior;
            }
        }
    }
}
