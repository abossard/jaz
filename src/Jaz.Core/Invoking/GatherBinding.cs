namespace Jaz;

public sealed class GatherBinding : IJazDescribable
{
    private readonly Func<CancellationToken, ValueTask<object?>>[] _operations;

    public GatherBinding(IEnumerable<Func<CancellationToken, ValueTask<object?>>> operations)
    {
        _operations = (operations ?? throw new ArgumentNullException(nameof(operations))).ToArray();
    }

    public string Describe() =>
        "Run awaitable operations concurrently. Cancel sibling operations when one operation fails.";

    public async ValueTask<IReadOnlyList<object?>> InvokeAsync(
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<object?>[] tasks = _operations.Select(operation =>
            RunAsync(operation, linked.Token)).ToArray();

        try
        {
            return await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            await linked.CancelAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
            }

            throw;
        }
    }

    public static async ValueTask<IReadOnlyList<object?>> GatherAsync(
        IEnumerable<Func<CancellationToken, ValueTask<object?>>> operations,
        CancellationToken cancellationToken = default) =>
        await new GatherBinding(operations).InvokeAsync(cancellationToken).ConfigureAwait(false);

    private static async Task<object?> RunAsync(
        Func<CancellationToken, ValueTask<object?>> operation,
        CancellationToken cancellationToken) =>
        await operation(cancellationToken).ConfigureAwait(false);
}
