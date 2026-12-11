#pragma warning disable MCPSDK001

using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace Jaz;

internal abstract record CopilotSessionEvent;

internal sealed record CopilotAssistantMessage(
    string? Content = null,
    IReadOnlyList<string>? ToolRequests = null) : CopilotSessionEvent;

internal sealed record CopilotAssistantUsage(
    long? InputTokens = null,
    long? OutputTokens = null,
    long? CacheReadTokens = null,
    long? CacheWriteTokens = null,
    long? ReasoningTokens = null,
    double? TotalNanoAiu = null,
    bool AiCreditsComplete = false,
    bool ContentFilterTriggered = false,
    string? FinishReason = null,
    string? Model = null,
    string? ProviderCallId = null,
    string? ServiceRequestId = null) : CopilotSessionEvent;

internal sealed record CopilotSessionError(
    string? Message = null,
    int? StatusCode = null,
    string? ErrorType = null,
    string? ErrorCode = null,
    string? ProviderErrorCode = null,
    string? Remediation = null,
    string? ProviderCallId = null,
    string? ServiceRequestId = null,
    double? RetryAfterSeconds = null,
    bool PolicyBlocked = false) : CopilotSessionEvent;

internal sealed record CopilotAssistantTurnRetry(
    string? Reason = null) : CopilotSessionEvent;

internal interface ICopilotRuntimeAdapter : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken);

    Task<ICopilotSessionAdapter> CreateSessionAsync(
        CreateSessionOptions options,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Model>> ListModelsAsync(CancellationToken cancellationToken);

    bool IsTransportFailure(Exception exception);
}

internal interface ICopilotSessionAdapter : IAsyncDisposable
{
    IDisposable Subscribe(Action<CopilotSessionEvent> handler);

    Task<CopilotAssistantMessage?> SendAndWaitAsync(
        string prompt,
        TimeSpan timeout,
        CancellationToken cancellationToken);

    Task AbortAsync(CancellationToken cancellationToken);
}

internal sealed class CopilotRuntimeAdapter : ICopilotRuntimeAdapter
{
    private readonly CopilotClient _client;

    public CopilotRuntimeAdapter(
        string? githubToken,
        string baseDirectory,
        RuntimeConnection? runtimeConnection,
        Func<string, RuntimeConnection>? runtimeConnectionFactory)
    {
        Directory.CreateDirectory(baseDirectory);

        _client = new CopilotClient(
            CreateClientOptions(
                githubToken,
                baseDirectory,
                runtimeConnection,
                runtimeConnectionFactory));
    }

    public Task StartAsync(CancellationToken cancellationToken) =>
        _client.StartAsync(cancellationToken);

    public async Task<ICopilotSessionAdapter> CreateSessionAsync(
        CreateSessionOptions options,
        CancellationToken cancellationToken)
    {
        CopilotSession session = await _client
            .CreateSessionAsync(options, cancellationToken)
            .ConfigureAwait(false);
        return new CopilotSessionAdapter(session);
    }

    public async Task<IReadOnlyList<Model>> ListModelsAsync(CancellationToken cancellationToken)
    {
        ModelList result = await _client.Rpc.Models
            .ListAsync(cancellationToken)
            .ConfigureAwait(false);
        return result.Models?.ToArray() ?? [];
    }

    public bool IsTransportFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is IOException)
            {
                return true;
            }
        }

        return false;
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    internal static CopilotClientOptions CreateClientOptions(
        string? githubToken,
        string baseDirectory,
        RuntimeConnection? runtimeConnection,
        Func<string, RuntimeConnection>? runtimeConnectionFactory)
    {
        RuntimeConnection runtime = runtimeConnection
            ?? runtimeConnectionFactory?.Invoke(baseDirectory)
            ?? RuntimeConnection.ForDefault(baseDirectory);
        if (runtime is null)
        {
            throw new InvalidOperationException("The Copilot runtime connection factory returned null.");
        }

        return new CopilotClientOptions
        {
            Mode = CopilotClientMode.Empty,
            Runtime = runtime,
            GitHub = new ClientGitHubOptions
            {
                Token = githubToken
            }
        };
    }
}

internal sealed class CopilotSessionAdapter : ICopilotSessionAdapter
{
    private readonly CopilotSession _session;

    public CopilotSessionAdapter(CopilotSession session)
    {
        _session = session;
    }

    public IDisposable Subscribe(Action<CopilotSessionEvent> handler) =>
        _session.On<SessionEvent>(sessionEvent =>
        {
            CopilotSessionEvent? mapped = sessionEvent switch
            {
                AssistantMessageEvent message => Map(message),
                AssistantUsageEvent usage => Map(usage),
                SessionErrorEvent error => Map(error),
                AssistantTurnRetryEvent retry => Map(retry),
                _ => null
            };
            if (mapped is not null)
            {
                handler(mapped);
            }
        });

    public async Task<CopilotAssistantMessage?> SendAndWaitAsync(
        string prompt,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        AssistantMessageEvent? message = await _session
            .SendAndWaitAsync(prompt, timeout, cancellationToken)
            .ConfigureAwait(false);
        return message is null ? null : Map(message);
    }

    public Task AbortAsync(CancellationToken cancellationToken) =>
        _session.AbortAsync(cancellationToken);

    public ValueTask DisposeAsync() => _session.DisposeAsync();

    private static CopilotAssistantMessage Map(AssistantMessageEvent message)
    {
        AssistantMessageData? data = message.Data;
        IReadOnlyList<string> tools = data?.ToolRequests is { } requests
            ? requests.Select(static request => request.Name ?? "?").ToArray()
            : [];
        return new CopilotAssistantMessage(data?.Content, tools);
    }

    private static CopilotAssistantUsage? Map(AssistantUsageEvent usage)
    {
        AssistantUsageData? data = usage.Data;
        if (data is null)
        {
            return null;
        }

        bool creditsComplete = data.AiCreditsStatus == AiCreditsStatus.Complete
            && data.CopilotUsage is not null;
        return new CopilotAssistantUsage(
            data.InputTokens,
            data.OutputTokens,
            data.CacheReadTokens,
            data.CacheWriteTokens,
            data.ReasoningTokens,
            data.CopilotUsage?.TotalNanoAiu,
            creditsComplete,
            data.ContentFilterTriggered == true,
            data.FinishReason,
            data.Model,
            data.ProviderCallId,
            data.ServiceRequestId);
    }

    private static CopilotSessionError? Map(SessionErrorEvent error)
    {
        SessionErrorData? data = error.Data;
        if (data is null)
        {
            return null;
        }

        return new CopilotSessionError(
            data.Message,
            data.StatusCode,
            data.ErrorType,
            data.ErrorCode,
            data.ProviderErrorCode,
            data.Remediation?.Value,
            data.ProviderCallId,
            data.ServiceRequestId,
            data.RetryAfterSeconds,
            data.DlpBlock is not null);
    }

    private static CopilotAssistantTurnRetry? Map(AssistantTurnRetryEvent retry)
    {
        AssistantTurnRetryData? data = retry.Data;
        return data is null ? null : new CopilotAssistantTurnRetry(data.Reason);
    }
}

#pragma warning restore MCPSDK001
