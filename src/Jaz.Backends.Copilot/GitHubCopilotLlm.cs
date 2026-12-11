#pragma warning disable MCPSDK001

using System.Buffers;
using System.Text.Json;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace Jaz;

public sealed class GitHubCopilotLlm : LlmBase, IAsyncDisposable
{
    private const decimal NanounitsPerAiUnit = 1_000_000_000m;
    private const decimal UsdPerAiUnit = 0.01m;
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(10);

    private readonly CopilotOptionsSnapshot _options;
    private readonly Func<ICopilotRuntimeAdapter> _runtimeFactory;
    private readonly SemaphoreSlim _runtimeGate = new(1, 1);
    private readonly SemaphoreSlim _reuseGate = new(1, 1);
    private readonly object _disposeSync = new();

    private ICopilotRuntimeAdapter? _runtime;
    private ICopilotSessionAdapter? _reusableSession;
    private ICopilotRuntimeAdapter? _reusableSessionRuntime;
    private string? _reusableSystemText;
    private CopilotTurn[] _reusableTurns = [];
    private bool _sessionRestartPending;
    private int _reuseInvalidated;
    private int _disposed;
    private Task? _disposeTask;

    public GitHubCopilotLlm(GitHubCopilotOptions options)
        : this(CreateSnapshot(options), null)
    {
    }

    public GitHubCopilotLlm(
        string model,
        string? githubToken = null,
        string? baseDirectory = null,
        TimeSpan? timeout = null,
        bool reuseSession = false,
        string? reasoningEffort = null,
        RetryPolicy? retryPolicy = null,
        RuntimeConnection? runtimeConnection = null,
        Func<string, RuntimeConnection>? runtimeConnectionFactory = null)
        : this(
            new GitHubCopilotOptions
            {
                Model = model,
                GitHubToken = githubToken,
                BaseDirectory = baseDirectory,
                Timeout = timeout ?? TimeSpan.FromSeconds(600),
                ReuseSession = reuseSession,
                ReasoningEffort = reasoningEffort,
                RetryPolicy = retryPolicy,
                RuntimeConnection = runtimeConnection,
                RuntimeConnectionFactory = runtimeConnectionFactory
            })
    {
    }

    internal GitHubCopilotLlm(
        GitHubCopilotOptions options,
        Func<ICopilotRuntimeAdapter> runtimeFactory)
        : this(CreateSnapshot(options), runtimeFactory)
    {
    }

    internal GitHubCopilotLlm(
        GitHubCopilotOptions options,
        ICopilotRuntimeAdapter runtime)
        : this(
            options,
            () => runtime ?? throw new ArgumentNullException(nameof(runtime)))
    {
    }

    private GitHubCopilotLlm(
        CopilotOptionsSnapshot options,
        Func<ICopilotRuntimeAdapter>? runtimeFactory)
        : base(
            new ModelInfo(options.Model, CanReportCost: true),
            options.RetryPolicy,
            null)
    {
        _options = options;
        _runtimeFactory = runtimeFactory ?? CreateRuntimeAdapter;
    }

    public async Task<IReadOnlyList<Model>> ListModelsAsync(
        CancellationToken cancellationToken = default)
    {
        ICopilotRuntimeAdapter runtime = await GetRuntimeAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            return await runtime.ListModelsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (!IsTransportFailure(runtime, exception))
            {
                throw;
            }

            await InvalidateRuntimeAsync(runtime).ConfigureAwait(false);
            throw new ApiConnectionException(
                $"Copilot connection lost while listing models: {exception.Message}",
                innerException: exception);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    protected override async ValueTask<LlmResponse> SendAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken)
    {
        CopilotConversation conversation = CopilotMessageMapper.Map(messages);
        ICopilotRuntimeAdapter runtime = await GetRuntimeAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            if (_options.ReuseSession)
            {
                if (await _reuseGate.WaitAsync(TimeSpan.Zero, cancellationToken)
                    .ConfigureAwait(false))
                {
                    try
                    {
                        return await CompleteReusingAsync(
                            runtime,
                            conversation,
                            cancellationToken)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        _reuseGate.Release();
                    }
                }

                Interlocked.Exchange(ref _reuseInvalidated, 1);
            }

            return await CompleteFreshAsync(runtime, conversation, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (!IsTransportFailure(runtime, exception))
            {
                throw;
            }

            await InvalidateRuntimeAsync(runtime).ConfigureAwait(false);
            throw new ApiConnectionException(
                $"Copilot connection lost: {exception.Message}",
                innerException: exception);
        }
    }

    private async Task<LlmResponse> CompleteFreshAsync(
        ICopilotRuntimeAdapter runtime,
        CopilotConversation conversation,
        CancellationToken cancellationToken)
    {
        ICopilotSessionAdapter session = await runtime.CreateSessionAsync(
            CreateSessionOptions(conversation.SystemText),
            cancellationToken).ConfigureAwait(false);
        try
        {
            CopilotTurnResult result = await SendTurnAsync(
                session,
                conversation.Prompt,
                sessionHasHistory: false,
                cancellationToken).ConfigureAwait(false);
            (string? content, int trimmed) = CopilotMessageMapper.Trim(
                result.Content,
                roleMarkers: conversation.Flattened,
                sessionMarkers: false);
            return BuildResponse(content, result.Usages, trimmed, sessionRestarted: false);
        }
        finally
        {
            await DisposeBoundedAsync(session).ConfigureAwait(false);
        }
    }

    private async Task<LlmResponse> CompleteReusingAsync(
        ICopilotRuntimeAdapter runtime,
        CopilotConversation conversation,
        CancellationToken cancellationToken)
    {
        bool externallyInvalidated = Interlocked.Exchange(ref _reuseInvalidated, 0) != 0;
        bool extends = _reusableSession is not null
            && ReferenceEquals(_reusableSessionRuntime, runtime)
            && string.Equals(
                _reusableSystemText,
                conversation.SystemText,
                StringComparison.Ordinal)
            && conversation.Turns.Count > _reusableTurns.Length
            && HasExactPrefix(conversation.Turns, _reusableTurns);
        bool restarted = _sessionRestartPending
            || (_reusableSession is not null && (!extends || externallyInvalidated));

        if (!extends || externallyInvalidated)
        {
            await DropReusableSessionAsync(markRestart: _reusableSession is not null)
                .ConfigureAwait(false);
            _reusableSystemText = conversation.SystemText;
        }

        if (_reusableSession is null)
        {
            _reusableSession = await runtime.CreateSessionAsync(
                CreateSessionOptions(conversation.SystemText),
                cancellationToken).ConfigureAwait(false);
            _reusableSessionRuntime = runtime;
            _reusableTurns = [];
        }

        int previousTurnCount = _reusableTurns.Length;
        List<CopilotTurn> newTurns = conversation.Turns
            .Skip(previousTurnCount)
            .ToList();
        (string prompt, bool _) = CopilotMessageMapper.Render(newTurns);

        CopilotTurnResult result;
        try
        {
            result = await SendTurnAsync(
                _reusableSession,
                prompt,
                sessionHasHistory: previousTurnCount > 0,
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await DropReusableSessionAsync(markRestart: true).ConfigureAwait(false);
            throw;
        }

        (string? content, int trimmed) = CopilotMessageMapper.Trim(
            result.Content,
            roleMarkers: true,
            sessionMarkers: true);
        if (trimmed > 0 || Interlocked.Exchange(ref _reuseInvalidated, 0) != 0)
        {
            await DropReusableSessionAsync(markRestart: true).ConfigureAwait(false);
        }
        else
        {
            _reusableTurns =
            [
                .. conversation.Turns,
                new CopilotTurn(MessageRole.Assistant, content ?? string.Empty)
            ];
            _sessionRestartPending = false;
        }

        return BuildResponse(content, result.Usages, trimmed, restarted);
    }

    private async Task<CopilotTurnResult> SendTurnAsync(
        ICopilotSessionAdapter session,
        string prompt,
        bool sessionHasHistory,
        CancellationToken cancellationToken)
    {
        TurnObserver observer = new();
        Task? abortTask = null;
        object abortSync = new();

        Task EnsureAbort()
        {
            lock (abortSync)
            {
                abortTask ??= AbortBoundedAsync(session);
                return abortTask;
            }
        }

        void Observe(CopilotSessionEvent sessionEvent)
        {
            if (observer.Observe(sessionEvent))
            {
                _ = EnsureAbort();
            }
        }

        IDisposable? subscription = null;
        CopilotAssistantMessage? response = null;
        try
        {
            subscription = session.Subscribe(Observe);
            try
            {
                response = await session.SendAndWaitAsync(
                    prompt,
                    _options.Timeout,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException exception)
            {
                await EnsureAbort().ConfigureAwait(false);
                ThrowObservedFailure(observer, sessionHasHistory, exception);
                throw new ApiTimeoutException(
                    $"Copilot did not answer within {_options.Timeout.TotalSeconds:0.###}s.",
                    innerException: exception);
            }
            catch (OperationCanceledException exception)
            {
                await EnsureAbort().ConfigureAwait(false);
                ThrowObservedFailure(observer, sessionHasHistory, exception);
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new RequestAbortedException(
                        "The Copilot request was cancelled.",
                        innerException: exception);
                }

                throw new ApiTimeoutException(
                    $"Copilot did not answer within {_options.Timeout.TotalSeconds:0.###}s.",
                    innerException: exception);
            }
            catch (Exception exception)
            {
                ThrowObservedFailure(observer, sessionHasHistory, exception);
                throw;
            }

            if (response is not null)
            {
                Observe(response);
            }
        }
        finally
        {
            DisposeSubscription(subscription);
            Task? pendingAbort;
            lock (abortSync)
            {
                pendingAbort = abortTask;
            }

            if (pendingAbort is not null)
            {
                await ObserveCompletionAsync(pendingAbort).ConfigureAwait(false);
            }
        }

        if (observer.HasToolCalls)
        {
            throw CreateToolCallException(observer.ToolRequests);
        }

        ThrowObservedFailure(observer, sessionHasHistory, null);
        CopilotAssistantMessage? reply = response ?? observer.LastMessage;
        if (reply is null)
        {
            throw new ServerException(
                "Copilot ended the turn without a reply; the assistant-message event was not received.",
                isRetryable: true);
        }

        return new CopilotTurnResult(reply.Content, observer.Usages);
    }

    private static void ThrowObservedFailure(
        TurnObserver observer,
        bool sessionHasHistory,
        Exception? innerException)
    {
        if (observer.HasToolCalls)
        {
            throw CreateToolCallException(observer.ToolRequests);
        }

        CopilotAssistantUsage? filtered = observer.FilteredUsage;
        if (filtered is not null)
        {
            string requestId = filtered.ProviderCallId
                ?? filtered.ServiceRequestId
                ?? string.Empty;
            throw new ContentPolicyViolationException(
                "Copilot blocked the prompt or response with its content filter, or the model refused it.",
                requestId: requestId.Length == 0 ? null : requestId,
                innerException: innerException);
        }

        CopilotSessionError? error = observer.Errors.Count > 0
            ? observer.Errors[0]
            : null;
        if (error is null)
        {
            return;
        }

        throw CopilotExceptionMapper.Map(
            error,
            sessionHasHistory,
            observer.RuntimeResent,
            innerException);
    }

    private static ApiResponseValidationException CreateToolCallException(
        IReadOnlyList<string> toolRequests)
    {
        string names = string.Join(
            ", ",
            toolRequests
                .Select(static name => string.IsNullOrWhiteSpace(name) ? "?" : name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static name => name, StringComparer.Ordinal));
        return new ApiResponseValidationException(
            $"Copilot answered with an unrequested tool call ({names}); the turn was aborted.",
            isRetryable: true);
    }

    private async Task<ICopilotRuntimeAdapter> GetRuntimeAsync(
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _runtimeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_runtime is not null)
            {
                return _runtime;
            }

            ICopilotRuntimeAdapter runtime = _runtimeFactory()
                ?? throw new InvalidOperationException(
                    "The Copilot runtime adapter factory returned null.");
            try
            {
                await runtime.StartAsync(cancellationToken).ConfigureAwait(false);
                _runtime = runtime;
                return runtime;
            }
            catch (Exception exception)
            {
                await DisposeBoundedAsync(runtime).ConfigureAwait(false);
                if (IsTransportFailure(runtime, exception))
                {
                    throw new ApiConnectionException(
                        $"Copilot could not start its runtime: {exception.Message}",
                        innerException: exception);
                }

                throw;
            }
        }
        finally
        {
            _runtimeGate.Release();
        }
    }

    private async Task InvalidateRuntimeAsync(ICopilotRuntimeAdapter runtime)
    {
        bool dispose = false;
        await _runtimeGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_runtime, runtime))
            {
                _runtime = null;
                dispose = true;
            }
        }
        finally
        {
            _runtimeGate.Release();
        }

        if (dispose)
        {
            await DisposeBoundedAsync(runtime).ConfigureAwait(false);
        }
    }

    private async Task DropReusableSessionAsync(bool markRestart)
    {
        ICopilotSessionAdapter? session = _reusableSession;
        bool hadSession = session is not null;
        _reusableSession = null;
        _reusableSessionRuntime = null;
        _reusableSystemText = null;
        _reusableTurns = [];
        if (markRestart && hadSession)
        {
            _sessionRestartPending = true;
        }

        if (session is not null)
        {
            await DisposeBoundedAsync(session).ConfigureAwait(false);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);

        await _reuseGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await DropReusableSessionAsync(markRestart: false).ConfigureAwait(false);
        }
        finally
        {
            _reuseGate.Release();
        }

        ICopilotRuntimeAdapter? runtime;
        await _runtimeGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            runtime = _runtime;
            _runtime = null;
        }
        finally
        {
            _runtimeGate.Release();
        }

        if (runtime is not null)
        {
            await DisposeBoundedAsync(runtime).ConfigureAwait(false);
        }
    }

    private CreateSessionOptions CreateSessionOptions(string systemText)
    {
        CreateSessionOptions options = new()
        {
            Model = _options.Model,
            WorkingDirectory = _options.BaseDirectory,
            SystemMessage = new SystemMessageConfig
            {
                Mode = SystemMessageMode.Replace,
                Content = systemText
            },
            Tools = new SessionToolOptions
            {
                AvailableTools = []
            },
            Events = new SessionEventOptions
            {
                Streaming = false
            }
        };
        if (_options.ReasoningEffort is { } reasoningEffort)
        {
            options.Inference = new SessionInferenceOptions
            {
                ReasoningEffort = reasoningEffort
            };
        }

        return options;
    }

    private ICopilotRuntimeAdapter CreateRuntimeAdapter() =>
        new CopilotRuntimeAdapter(
            _options.GitHubToken,
            _options.BaseDirectory,
            _options.RuntimeConnection,
            _options.RuntimeConnectionFactory);

    private static LlmResponse BuildResponse(
        string? content,
        IReadOnlyList<CopilotAssistantUsage> usages,
        int trimmedCharacters,
        bool sessionRestarted)
    {
        long promptTokens = Sum(usages, static usage => usage.InputTokens);
        long completionTokens = Sum(usages, static usage => usage.OutputTokens);
        long cachedTokens = Sum(usages, static usage => usage.CacheReadTokens);
        long cacheWriteTokens = Sum(usages, static usage => usage.CacheWriteTokens);
        long reasoningTokens = Sum(usages, static usage => usage.ReasoningTokens);

        decimal? aiCredits = GetAiCredits(usages);
        Dictionary<string, JsonElement> extra =
            new(StringComparer.Ordinal);
        if (aiCredits is { } credits)
        {
            extra["copilot_ai_credits"] = JsonNumber(credits);
        }

        if (trimmedCharacters > 0)
        {
            extra["trimmed_chars"] = JsonNumber(trimmedCharacters);
        }

        if (sessionRestarted)
        {
            extra["session_restarted"] = JsonBoolean(true);
        }

        if (cacheWriteTokens > 0)
        {
            extra["cache_creation_input_tokens"] = JsonNumber(cacheWriteTokens);
        }

        if (reasoningTokens > 0)
        {
            extra["reasoning_tokens"] = JsonNumber(reasoningTokens);
        }

        if (usages.Count > 1)
        {
            extra["copilot_model_calls"] = JsonNumber(usages.Count);
        }

        if (usages.Count > 0)
        {
            CopilotAssistantUsage last = usages[^1];
            if (!string.IsNullOrEmpty(last.Model))
            {
                extra["copilot_model"] = JsonString(last.Model);
            }

            if (!string.IsNullOrEmpty(last.FinishReason))
            {
                extra["finish_reason"] = JsonString(last.FinishReason);
            }
        }

        return new LlmResponse(
            content,
            promptTokens,
            completionTokens,
            cachedTokens,
            aiCredits * UsdPerAiUnit,
            extra);
    }

    private static long Sum(
        IReadOnlyList<CopilotAssistantUsage> usages,
        Func<CopilotAssistantUsage, long?> selector)
    {
        long result = 0;
        foreach (CopilotAssistantUsage usage in usages)
        {
            result += selector(usage) ?? 0;
        }

        return result;
    }

    private static decimal? GetAiCredits(
        IReadOnlyList<CopilotAssistantUsage> usages)
    {
        if (usages.Count == 0)
        {
            return null;
        }

        decimal totalNanoAiu = 0;
        foreach (CopilotAssistantUsage usage in usages)
        {
            if (!usage.AiCreditsComplete
                || usage.TotalNanoAiu is not { } value
                || !double.IsFinite(value)
                || value < 0
                || !TryToDecimal(value, out decimal nanoAiu))
            {
                return null;
            }

            totalNanoAiu += nanoAiu;
        }

        return totalNanoAiu / NanounitsPerAiUnit;
    }

    private static bool TryToDecimal(double value, out decimal result)
    {
        try
        {
            result = (decimal)value;
            return true;
        }
        catch (OverflowException)
        {
            result = default;
            return false;
        }
    }

    private static JsonElement JsonString(string value) =>
        JsonElement(static (writer, value) => writer.WriteStringValue(value), value);

    private static JsonElement JsonNumber(long value) =>
        JsonElement(static (writer, value) => writer.WriteNumberValue(value), value);

    private static JsonElement JsonNumber(int value) =>
        JsonElement(static (writer, value) => writer.WriteNumberValue(value), value);

    private static JsonElement JsonNumber(decimal value) =>
        JsonElement(static (writer, value) => writer.WriteNumberValue(value), value);

    private static JsonElement JsonBoolean(bool value) =>
        JsonElement(static (writer, value) => writer.WriteBooleanValue(value), value);

    private static JsonElement JsonElement<T>(
        Action<Utf8JsonWriter, T> write,
        T value)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            write(writer, value);
        }

        using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static async Task AbortBoundedAsync(ICopilotSessionAdapter session) =>
        await CleanupBoundedAsync(
            cancellationToken => session.AbortAsync(cancellationToken)).ConfigureAwait(false);

    private static async Task DisposeBoundedAsync(IAsyncDisposable disposable) =>
        await CleanupBoundedAsync(
            _ => disposable.DisposeAsync().AsTask()).ConfigureAwait(false);

    private static async Task CleanupBoundedAsync(
        Func<CancellationToken, Task> operation)
    {
        Task task;
        using CancellationTokenSource timeout = new(CleanupTimeout);
        try
        {
            task = operation(timeout.Token);
        }
        catch
        {
            return;
        }

        try
        {
            await task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            _ = ObserveCompletionAsync(task);
        }
    }

    private static async Task ObserveCompletionAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static bool HasExactPrefix(
        IReadOnlyList<CopilotTurn> turns,
        IReadOnlyList<CopilotTurn> prefix)
    {
        for (int index = 0; index < prefix.Count; index++)
        {
            if (turns[index] != prefix[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsTransportFailure(
        ICopilotRuntimeAdapter runtime,
        Exception exception)
    {
        if (exception is LlmException
            or TimeoutException
            or OperationCanceledException)
        {
            return false;
        }

        try
        {
            return runtime.IsTransportFailure(exception);
        }
        catch
        {
            return false;
        }
    }

    private static void DisposeSubscription(IDisposable? subscription)
    {
        try
        {
            subscription?.Dispose();
        }
        catch
        {
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(GitHubCopilotLlm));
        }
    }

    private static CopilotOptionsSnapshot CreateSnapshot(
        GitHubCopilotOptions? options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw new ArgumentException(
                "The Copilot model must not be empty.",
                nameof(options));
        }

        if (options.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.Timeout),
                "The Copilot timeout must be positive.");
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string baseDirectory = options.BaseDirectory
            ?? Path.Combine(
                string.IsNullOrEmpty(home) ? Environment.CurrentDirectory : home,
                ".jaz",
                "copilot");
        return new CopilotOptionsSnapshot(
            options.Model,
            options.GitHubToken,
            Path.GetFullPath(baseDirectory),
            options.Timeout,
            options.ReuseSession,
            options.ReasoningEffort,
            options.RetryPolicy,
            options.RuntimeConnection,
            options.RuntimeConnectionFactory);
    }

    private sealed record CopilotOptionsSnapshot(
        string Model,
        string? GitHubToken,
        string BaseDirectory,
        TimeSpan Timeout,
        bool ReuseSession,
        string? ReasoningEffort,
        RetryPolicy? RetryPolicy,
        RuntimeConnection? RuntimeConnection,
        Func<string, RuntimeConnection>? RuntimeConnectionFactory);

    private sealed record CopilotTurnResult(
        string? Content,
        IReadOnlyList<CopilotAssistantUsage> Usages);

    private sealed class TurnObserver
    {
        private readonly object _sync = new();
        private readonly List<CopilotAssistantUsage> _usages = [];
        private readonly List<CopilotSessionError> _errors = [];
        private readonly HashSet<string> _toolRequests = new(StringComparer.Ordinal);

        public bool HasToolCalls
        {
            get
            {
                lock (_sync)
                {
                    return _toolRequests.Count > 0;
                }
            }
        }

        public CopilotAssistantMessage? LastMessage
        {
            get
            {
                lock (_sync)
                {
                    return _lastMessage;
                }
            }
        }

        public IReadOnlyList<string> ToolRequests
        {
            get
            {
                lock (_sync)
                {
                    return _toolRequests.OrderBy(static name => name, StringComparer.Ordinal).ToArray();
                }
            }
        }

        public IReadOnlyList<CopilotAssistantUsage> Usages
        {
            get
            {
                lock (_sync)
                {
                    return _usages.ToArray();
                }
            }
        }

        public IReadOnlyList<CopilotSessionError> Errors
        {
            get
            {
                lock (_sync)
                {
                    return _errors.ToArray();
                }
            }
        }

        public bool RuntimeResent
        {
            get
            {
                lock (_sync)
                {
                    return _runtimeResent;
                }
            }
        }

        public CopilotAssistantUsage? FilteredUsage
        {
            get
            {
                lock (_sync)
                {
                    return _usages.LastOrDefault(static usage =>
                        usage.ContentFilterTriggered
                        || string.Equals(
                            usage.FinishReason,
                            "content_filter",
                            StringComparison.Ordinal));
                }
            }
        }

        private CopilotAssistantMessage? _lastMessage;
        private bool _runtimeResent;

        public bool Observe(CopilotSessionEvent sessionEvent)
        {
            bool foundFirstToolCall = false;
            lock (_sync)
            {
                switch (sessionEvent)
                {
                    case CopilotAssistantMessage message:
                        _lastMessage = message;
                        if (message.ToolRequests is not null
                            && message.ToolRequests.Count > 0)
                        {
                            foundFirstToolCall = _toolRequests.Count == 0;
                            foreach (string name in message.ToolRequests)
                            {
                                _toolRequests.Add(name);
                            }
                        }

                        break;
                    case CopilotAssistantUsage usage:
                        _usages.Add(usage);
                        break;
                    case CopilotSessionError error:
                        _errors.Add(error);
                        break;
                    case CopilotAssistantTurnRetry retry:
                        _runtimeResent |= CopilotExceptionMapper.IsResendReason(retry.Reason);
                        break;
                }
            }

            return foundFirstToolCall;
        }
    }
}

#pragma warning restore MCPSDK001
