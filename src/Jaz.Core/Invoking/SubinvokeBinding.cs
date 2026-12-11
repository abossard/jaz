namespace Jaz;

public sealed class SubinvokeBinding
{
    private Func<InvokeRequest, CancellationToken, ValueTask<object?>> _invokeAsync;

    public SubinvokeBinding(
        string name,
        ReplExecutionMode mode,
        Func<InvokeRequest, CancellationToken, ValueTask<object?>> invokeAsync)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        ExecutionMode = mode;
        _invokeAsync = invokeAsync ?? throw new ArgumentNullException(nameof(invokeAsync));
    }

    public string Name { get; }

    public ReplExecutionMode ExecutionMode { get; }

    public string Description =>
        ExecutionMode == ReplExecutionMode.Asynchronous
            ? $"Call and await `{Name}(name: value, ...)` to launch a recursive JAZ invocation. Each named argument becomes an input variable of the child. Example: `await {Name}(prompt: \"...\", topic: \"...\")`."
            : $"Call `{Name}(name: value, ...)` to launch a recursive JAZ invocation. Each named argument becomes an input variable of the child. Example: `{Name}(prompt: \"...\", topic: \"...\")`.";

    public ValueTask<object?> InvokeAsync(
        InvokeRequest request,
        CancellationToken cancellationToken = default) =>
        _invokeAsync(request ?? throw new ArgumentNullException(nameof(request)), cancellationToken);

    public ValueTask<object?> InvokeAsync(
        IReadOnlyDictionary<string, object?> inputs,
        CancellationToken cancellationToken = default) =>
        InvokeAsync(new InvokeRequest(inputs), cancellationToken);

    public object? Invoke(
        InvokeRequest request,
        CancellationToken cancellationToken = default)
    {
        if (ExecutionMode != ReplExecutionMode.Synchronous)
        {
            throw new InvalidOperationException($"'{Name}' is asynchronous. Use '{Name}.InvokeAsync' instead.");
        }

        return InvokeAsync(request, cancellationToken).AsTask().GetAwaiter().GetResult();
    }

    public object? Invoke(
        IReadOnlyDictionary<string, object?> inputs,
        CancellationToken cancellationToken = default) =>
        Invoke(new InvokeRequest(inputs), cancellationToken);

    internal void Retarget(Func<InvokeRequest, CancellationToken, ValueTask<object?>> invokeAsync) =>
        _invokeAsync = invokeAsync ?? throw new ArgumentNullException(nameof(invokeAsync));
}
