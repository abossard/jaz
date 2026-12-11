namespace Jaz;

public static class Jaz
{
    public static object? Invoke(InvokeRequest request, params Hook[] hooks)
    {
        ArgumentNullException.ThrowIfNull(request);
        return AgentLoop.RunAsync(request, hooks, ReplExecutionMode.Synchronous, cancellationToken: default)
            .AsTask()
            .GetAwaiter()
            .GetResult();
    }

    public static T Invoke<T>(
        ReturnType<T> returnType,
        InvokeRequest request,
        params Hook[] hooks)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(request);
        object? value = AgentLoop.RunAsync(
                request,
                [.. hooks, returnType],
                ReplExecutionMode.Synchronous,
                cancellationToken: default)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        return returnType.Descriptor.Require(value);
    }

    public static async ValueTask<object?> InvokeAsync(
        InvokeRequest request,
        params Hook[] hooks) =>
        await AgentLoop.RunAsync(
                request,
                hooks,
                ReplExecutionMode.Asynchronous,
                cancellationToken: default)
            .ConfigureAwait(false);

    public static async ValueTask<T> InvokeAsync<T>(
        ReturnType<T> returnType,
        InvokeRequest request,
        params Hook[] hooks)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(request);
        object? value = await AgentLoop.RunAsync(
                request,
                [.. hooks, returnType],
                ReplExecutionMode.Asynchronous,
                cancellationToken: default)
            .ConfigureAwait(false);
        return returnType.Descriptor.Require(value);
    }

    public static object? Invoke(
        InvokeRequest request,
        CancellationToken cancellationToken,
        params Hook[] hooks) =>
        AgentLoop.RunAsync(request, hooks, ReplExecutionMode.Synchronous, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();

    public static T Invoke<T>(
        ReturnType<T> returnType,
        InvokeRequest request,
        CancellationToken cancellationToken,
        params Hook[] hooks)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        object? value = AgentLoop.RunAsync(
                request,
                [.. hooks, returnType],
                ReplExecutionMode.Synchronous,
                cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        return returnType.Descriptor.Require(value);
    }

    public static async ValueTask<object?> InvokeAsync(
        InvokeRequest request,
        CancellationToken cancellationToken,
        params Hook[] hooks) =>
        await AgentLoop.RunAsync(
                request,
                hooks,
                ReplExecutionMode.Asynchronous,
                cancellationToken)
            .ConfigureAwait(false);

    public static async ValueTask<T> InvokeAsync<T>(
        ReturnType<T> returnType,
        InvokeRequest request,
        CancellationToken cancellationToken,
        params Hook[] hooks)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        object? value = await AgentLoop.RunAsync(
                request,
                [.. hooks, returnType],
                ReplExecutionMode.Asynchronous,
                cancellationToken)
            .ConfigureAwait(false);
        return returnType.Descriptor.Require(value);
    }

    public static void Configure(JazConfig config) => ConfigRuntime.Configure(config);

    public static void Configure(ConfigOverride update) => ConfigRuntime.Configure(update);

    public static void Configure(
        ILlm? llm = null,
        IRepl? repl = null,
        IProtocol? protocol = null) =>
        ConfigRuntime.Configure(new ConfigOverride(llm, repl, protocol));

    public static JazConfig GetConfig() => ConfigRuntime.GetConfig();
}
