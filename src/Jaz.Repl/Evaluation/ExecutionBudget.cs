using System.Diagnostics;

namespace Jaz.Repl.Evaluation;

internal sealed class ExecutionBudget
{
    private readonly long _instructionLimit;
    private readonly Stopwatch _stopwatch;
    private long _ticks;

    public ExecutionBudget(long instructionLimit, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (instructionLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(instructionLimit),
                "The instruction limit must be positive.");
        }

        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must be positive.");
        }

        CancellationToken = cancellationToken;
        Timeout = timeout;
        _instructionLimit = instructionLimit;
        _stopwatch = Stopwatch.StartNew();
    }

    public CancellationToken CancellationToken { get; }

    public TimeSpan Timeout { get; }

    public long Count => Interlocked.Read(ref _ticks);

    public void Tick()
    {
        CancellationToken.ThrowIfCancellationRequested();
        long count = Interlocked.Increment(ref _ticks);
        if (count > _instructionLimit)
        {
            throw new IterationLimitExhaustedException(
                $"The script exceeded its instruction limit of {_instructionLimit}.");
        }

        if ((count & 255) == 0 && _stopwatch.Elapsed > Timeout)
        {
            CancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException(
                $"The script exceeded its timeout of {Timeout}.",
                CancellationToken);
        }
    }
}
