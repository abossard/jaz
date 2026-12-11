using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Jaz;

internal sealed class StdioHostServer : IAsyncDisposable
{
    public const string ProtocolVersion = "1.0";

    private static readonly string[] Capabilities =
    [
        "initialize",
        "configure",
        "execute_csharp",
        "invoke_agent",
        "cancel",
        "list_vars",
        "inspect_var",
        "clear_conversation",
        "reset_vars",
        "list_models",
        "load_trace",
        "shutdown",
        "stream_events",
        "vscode_lm_bridge"
    ];

    private static readonly HashSet<string> FrameworkNames = new(StringComparer.Ordinal)
    {
        "gather",
        "ainvoke",
        "invoke",
        "__history__",
        "_",
        "__jaz_mock_host_dictionary",
        "ainvoke",
        "invoke"
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly TextWriter _error;
    private readonly Func<CliOptions, Func<LmCompleteParams, CancellationToken, Task<LmCompleteResult>>, ILlm> _backendFactory;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<StdioIncomingMessage>> _pendingHostRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _knownSecrets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _inFlightTasks = new(StringComparer.Ordinal);
    private readonly AsyncLocal<string?> _activeRequestId = new();

    private CliOptions _options;
    private SharedCSharpRepl _repl;
    private JazThread _thread = new();
    private ILlm _llm;
    private long _seq;
    private long _hostRequestSeq;
    private int _shutdownRequested;
    private bool _disposed;

    public StdioHostServer(
        CliOptions options,
        Stream input,
        Stream output,
        TextWriter? error = null,
        Func<CliOptions, Func<LmCompleteParams, CancellationToken, Task<LmCompleteResult>>, ILlm>? backendFactory = null)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).NormalizeEnvironment();
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _error = error ?? TextWriter.Null;
        _backendFactory = backendFactory ?? CreateDefaultLlm;

        foreach (string secret in SecretRedactor.CollectEnvironmentSecrets())
        {
            _knownSecrets[secret] = 0;
        }

        RegisterSecret(_options.ApiKey);
        _repl = new SharedCSharpRepl();
        _llm = _backendFactory(_options, SendLmCompleteAsync);
        Jaz.Configure(new JazConfig(_llm, _repl, new CodeOnlyProtocol()));
    }

    public static async Task<int> RunAsync(
        CliOptions options,
        Stream input,
        Stream output,
        TextWriter? error = null,
        CancellationToken cancellationToken = default)
    {
        await using StdioHostServer server = new(options, input, output, error);
        return await server.ServeAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> ServeAsync(CancellationToken cancellationToken = default)
    {
        using StreamReader reader = new(_input, Utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 8192, leaveOpen: true);

        try
        {
            while (!cancellationToken.IsCancellationRequested &&
                   Volatile.Read(ref _shutdownRequested) == 0)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                StdioIncomingMessage? message;
                try
                {
                    message = JsonSerializer.Deserialize(line, StdioJsonContext.Default.StdioIncomingMessage);
                }
                catch (JsonException exception)
                {
                    await WriteErrorAsync(
                        string.Empty,
                        "invalid_json",
                        "Failed to parse NDJSON request.",
                        exception.Message).ConfigureAwait(false);
                    continue;
                }

                if (message is null)
                {
                    continue;
                }

                if (string.Equals(message.Type, "host_response", StringComparison.OrdinalIgnoreCase))
                {
                    CompleteHostResponse(message);
                    continue;
                }

                string requestId = string.IsNullOrWhiteSpace(message.Id)
                    ? Guid.NewGuid().ToString("N")
                    : message.Id;
                string method = message.Method?.Trim() ?? string.Empty;

                CancellationTokenSource requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _activeRequests[requestId] = requestCts;

                Task task = Task.Run(
                    () => ProcessRequestAsync(requestId, method, message.Params, requestCts),
                    CancellationToken.None);
                _inFlightTasks[requestId] = task;
                _ = task.ContinueWith(
                    _ =>
                    {
                        _inFlightTasks.TryRemove(requestId, out Task? _);
                        _activeRequests.TryRemove(requestId, out CancellationTokenSource? removed);
                        removed?.Dispose();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                if (string.Equals(method, "shutdown", StringComparison.Ordinal))
                {
                    await task.ConfigureAwait(false);
                    break;
                }
            }
        }
        finally
        {
            CancelAllActive();
            FailAllPendingHostRequests("The JAZ stdio host is shutting down.");
            Task[] remaining = _inFlightTasks.Values.ToArray();
            if (remaining.Length > 0)
            {
                try
                {
                    await Task.WhenAll(remaining).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        return 0;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelAllActive();
        FailAllPendingHostRequests("The JAZ stdio host was disposed.");
        await BackendFactory.DisposeAsync(_llm).ConfigureAwait(false);
        _writeGate.Dispose();
        _sessionGate.Dispose();
    }

    private async Task ProcessRequestAsync(
        string requestId,
        string method,
        JsonElement? parameters,
        CancellationTokenSource requestCts)
    {
        CancellationToken cancellationToken = requestCts.Token;
        _activeRequestId.Value = requestId;
        try
        {
            switch (method)
            {
                case "initialize":
                    await HandleInitializeAsync(requestId).ConfigureAwait(false);
                    break;
                case "configure":
                    await HandleConfigureAsync(requestId, parameters, cancellationToken).ConfigureAwait(false);
                    break;
                case "execute_csharp":
                    await HandleExecuteCSharpAsync(requestId, parameters, cancellationToken).ConfigureAwait(false);
                    break;
                case "invoke_agent":
                    await HandleInvokeAgentAsync(requestId, parameters, cancellationToken).ConfigureAwait(false);
                    break;
                case "cancel":
                    await HandleCancelAsync(requestId, parameters).ConfigureAwait(false);
                    break;
                case "list_vars":
                    await HandleListVarsAsync(requestId, parameters).ConfigureAwait(false);
                    break;
                case "inspect_var":
                    await HandleInspectVarAsync(requestId, parameters, cancellationToken).ConfigureAwait(false);
                    break;
                case "clear_conversation":
                    await HandleClearConversationAsync(requestId, cancellationToken).ConfigureAwait(false);
                    break;
                case "reset_vars":
                    await HandleResetVarsAsync(requestId, cancellationToken).ConfigureAwait(false);
                    break;
                case "list_models":
                    await HandleListModelsAsync(requestId, cancellationToken).ConfigureAwait(false);
                    break;
                case "load_trace":
                    await HandleLoadTraceAsync(requestId, parameters).ConfigureAwait(false);
                    break;
                case "shutdown":
                    await HandleShutdownAsync(requestId).ConfigureAwait(false);
                    break;
                default:
                    await WriteErrorAsync(
                        requestId,
                        "method_not_found",
                        $"Unknown method '{method}'.").ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            await WriteErrorAsync(requestId, "cancelled", "Request was cancelled.").ConfigureAwait(false);
        }
        catch (CliUsageException exception)
        {
            await WriteErrorAsync(requestId, "invalid_params", Redact(exception.Message)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await WriteErrorAsync(
                requestId,
                "execution_error",
                Redact(exception.Message),
                exception.GetType().Name).ConfigureAwait(false);
        }
        finally
        {
            _activeRequestId.Value = null;
        }
    }

    private async Task HandleInitializeAsync(string requestId)
    {
        InitializeResult result = new(
            ProtocolVersion,
            Environment.Version.ToString(),
            "1.0",
            _options.Backend,
            _options.EffectiveModel,
            Capabilities,
            _options.MaxCost,
            _options.MaxIterations);
        await WriteResultAsync(requestId, result, StdioJsonContext.Default.InitializeResult).ConfigureAwait(false);
    }

    private async Task HandleConfigureAsync(
        string requestId,
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        ConfigureParams cfg = DeserializeParams(parameters, StdioJsonContext.Default.ConfigureParams)
            ?? new ConfigureParams();

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string backend = string.IsNullOrWhiteSpace(cfg.Backend)
                ? _options.Backend
                : cfg.Backend.Trim().ToLowerInvariant();
            if (backend is not ("mock" or "copilot" or "foundry" or "vscode-lm"))
            {
                throw new CliUsageException(
                    $"Unknown backend '{backend}'. Expected mock, copilot, foundry, or vscode-lm.");
            }

            string? model = cfg.Model is not null
                ? (string.IsNullOrWhiteSpace(cfg.Model) ? null : cfg.Model.Trim())
                : (_options.Backend.Equals(backend, StringComparison.OrdinalIgnoreCase) ? _options.Model : null);

            Uri? endpoint = cfg.Endpoint is not null
                ? (string.IsNullOrWhiteSpace(cfg.Endpoint)
                    ? null
                    : OptionParser.ParseEndpoint(cfg.Endpoint.Trim(), "endpoint"))
                : (backend == "foundry" ? _options.Endpoint : null);

            string? apiKey = cfg.ApiKey is not null
                ? (string.IsNullOrWhiteSpace(cfg.ApiKey) ? null : cfg.ApiKey)
                : (backend == "foundry" ? _options.ApiKey : null);
            RegisterSecret(apiKey);

            decimal? maxCost = cfg.ClearMaxCost == true
                ? null
                : (cfg.MaxCost ?? _options.MaxCost);
            if (maxCost is < 0)
            {
                throw new CliUsageException("maxCost must be nonnegative.");
            }

            int? maxIterations = cfg.ClearMaxIterations == true
                ? null
                : (cfg.MaxIterations ?? _options.MaxIterations);
            if (maxIterations is <= 0)
            {
                throw new CliUsageException("maxIterations must be a positive integer.");
            }

            CliOptions updated = (_options with
            {
                Backend = backend,
                BackendSpecified = true,
                Model = model,
                ModelSpecified = model is not null,
                Endpoint = backend == "foundry" ? endpoint : null,
                ApiKey = backend == "foundry" ? apiKey : null,
                MaxCost = maxCost,
                MaxIterations = maxIterations
            }).NormalizeEnvironment();

            ILlm replacement = _backendFactory(updated, SendLmCompleteAsync);
            ILlm previous = _llm;
            _llm = replacement;
            _options = updated;
            Jaz.Configure(new JazConfig(_llm, _repl, new CodeOnlyProtocol()));

            if (!ReferenceEquals(previous, replacement))
            {
                await BackendFactory.DisposeAsync(previous).ConfigureAwait(false);
            }

            ConfigureResult result = new(
                _options.Backend,
                _options.EffectiveModel,
                _options.Endpoint?.ToString(),
                _options.MaxCost,
                _options.MaxIterations);
            await WriteResultAsync(requestId, result, StdioJsonContext.Default.ConfigureResult).ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task HandleExecuteCSharpAsync(
        string requestId,
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        ExecuteCSharpParams req = DeserializeParams(parameters, StdioJsonContext.Default.ExecuteCSharpParams)
            ?? throw new CliUsageException("execute_csharp requires a 'code' parameter.");
        if (req.Code is null)
        {
            throw new CliUsageException("execute_csharp requires a 'code' parameter.");
        }

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long started = Stopwatch.GetTimestamp();
            string codeId = "user-" + requestId;
            (ExecResult execResult, string capturedOutput) = await _repl.ExecuteUserAsync(req.Code, codeId, cancellationToken)
                .ConfigureAwait(false);
            double durationMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2);

            string stdout = capturedOutput;
            object? valueObj = null;
            bool hasValue = false;
            string? error = null;
            bool succeeded = true;

            switch (execResult)
            {
                case Continue { Exception: not null } failedCont:
                    stdout = string.IsNullOrEmpty(capturedOutput) ? failedCont.Output : capturedOutput;
                    error = Redact($"{failedCont.Exception.GetType().Name}: {failedCont.Exception.Message}");
                    succeeded = false;
                    break;
                case Continue cont:
                    stdout = string.IsNullOrEmpty(capturedOutput) ? cont.Output : capturedOutput;
                    if (_repl.GetNamespace(_repl.State).TryGetValue("_", out object? underscore))
                    {
                        valueObj = underscore;
                        hasValue = underscore is not null;
                    }
                    break;
                case Return returned:
                    valueObj = returned.Value;
                    hasValue = true;
                    break;
                case Raise raised:
                    error = Redact($"{raised.Exception.GetType().Name}: {raised.Exception.Message}");
                    succeeded = false;
                    break;
            }

            string redactedStdout = Redact(stdout);
            string? formattedValue = hasValue
                ? SecretRedactor.BoundAndRedact(ValueRenderer.RenderText(valueObj), 16_000, GetSecrets())
                : null;
            string? typeName = hasValue ? ValueRenderer.TypeName(valueObj) : null;

            EmitEventSync(new JazTraceEvent
            {
                Seq = NextSeq(),
                RequestId = requestId,
                InvokeId = "repl-user-" + requestId,
                Depth = 1,
                Span = "repl_user",
                Stage = "exit",
                TimestampUtc = DateTimeOffset.UtcNow,
                ElapsedMs = durationMs,
                Code = SecretRedactor.BoundAndRedact(req.Code, 16_000, GetSecrets()),
                Stdout = redactedStdout.Length > 0 ? redactedStdout : null,
                ReturnValue = formattedValue,
                Exception = error,
                Outcome = succeeded ? "completed" : "failed"
            });

            ExecuteCSharpResult result = new(
                requestId,
                redactedStdout,
                formattedValue,
                typeName,
                error,
                durationMs,
                succeeded);
            await WriteResultAsync(requestId, result, StdioJsonContext.Default.ExecuteCSharpResult)
                .ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task HandleInvokeAgentAsync(
        string requestId,
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        InvokeAgentParams req = DeserializeParams(parameters, StdioJsonContext.Default.InvokeAgentParams)
            ?? throw new CliUsageException("invoke_agent requires a 'prompt' parameter.");
        if (string.IsNullOrWhiteSpace(req.Prompt))
        {
            throw new CliUsageException("An agent prompt is required.");
        }

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long started = Stopwatch.GetTimestamp();
            string? target = string.IsNullOrWhiteSpace(req.Target) ? null : req.Target.Trim();
            string? returnType = string.IsNullOrWhiteSpace(req.ReturnType) ? null : req.ReturnType.Trim();

            if (_options.Backend.Equals("mock", StringComparison.OrdinalIgnoreCase) &&
                returnType is not null &&
                (returnType.Equals("dict", StringComparison.OrdinalIgnoreCase) ||
                 returnType.Equals("dictionary", StringComparison.OrdinalIgnoreCase) ||
                 returnType.Equals("ireadonlydictionary<string, object?>", StringComparison.OrdinalIgnoreCase)))
            {
                _repl.AddToNamespace(
                    _repl.State,
                    new Dictionary<string, object?>
                    {
                        ["__jaz_mock_host_dictionary"] = CreateMockDictionary(req.Prompt)
                    });
            }

            Dictionary<string, object?> inputs = new(StringComparer.Ordinal)
            {
                ["prompt"] = req.Prompt,
                ["__jaz_live_repl_variables"] = BuildLiveVariableSummary()
            };
            Dictionary<string, object?> metadata = new(StringComparer.Ordinal)
            {
                ["cli_prompt"] = req.Prompt
            };
            if (target is not null)
            {
                metadata["cli_target"] = target;
            }

            if (returnType is not null)
            {
                metadata["cli_return_type"] = returnType;
            }

            List<Hook> invokeHooks = [];
            decimal? maxCost = req.MaxCost ?? _options.MaxCost;
            if (maxCost is decimal costLimit && _llm.ModelInfo.CanReportCost)
            {
                invokeHooks.Add(new BudgetPool(maximumCostUsd: costLimit));
            }

            int maxIterations = req.MaxIterations ?? _options.MaxIterations ?? 64;
            invokeHooks.Add(new IterationLimit(maxIterations));

            StdioTraceHook traceHook = new(
                requestId,
                NextSeq,
                EmitEventSync,
                GetSecrets);

            InvokeRequest invokeRequest = new(
                inputs,
                _thread,
                metadata: metadata);

            Jaz.Configure(new JazConfig(_llm, _repl, new CodeOnlyProtocol()));

            object? answer = null;
            string outcome = "completed";
            string? error = null;

            using (traceHook.Activate())
            using (new RecursionLimit(3).Activate())
            {
                try
                {
                    answer = returnType is null
                        ? await Jaz.InvokeAsync(
                                invokeRequest,
                                cancellationToken,
                                invokeHooks.ToArray())
                            .ConfigureAwait(false)
                        : await InvokeTypedAsync(
                                returnType,
                                invokeRequest,
                                invokeHooks.ToArray(),
                                cancellationToken)
                            .ConfigureAwait(false);

                    if (target is not null)
                    {
                        _repl.AddToNamespace(
                            _repl.State,
                            new Dictionary<string, object?> { [target] = answer });
                    }
                }
                catch (Exception exception) when (
                    exception is OperationCanceledException or RequestAbortedException ||
                    cancellationToken.IsCancellationRequested)
                {
                    outcome = "cancelled";
                    error = Redact($"{exception.GetType().Name}: {exception.Message}");
                }
                catch (Exception exception)
                {
                    outcome = "failed";
                    error = Redact($"{exception.GetType().Name}: {exception.Message}");
                }
            }

            double durationMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2);
            (int steps, long promptTokens, long completionTokens, long cachedTokens, decimal costUsd) =
                traceHook.GetSummary();

            string? valueText = outcome == "completed"
                ? SecretRedactor.BoundAndRedact(ValueRenderer.RenderText(answer), 16_000, GetSecrets())
                : null;
            string? typeName = outcome == "completed" ? ValueRenderer.TypeName(answer) : null;

            InvokeAgentResult result = new(
                requestId,
                traceHook.RootInvokeId,
                valueText,
                typeName,
                target,
                returnType,
                outcome,
                error,
                durationMs,
                steps,
                promptTokens,
                completionTokens,
                cachedTokens,
                costUsd);
            await WriteResultAsync(requestId, result, StdioJsonContext.Default.InvokeAgentResult)
                .ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task HandleCancelAsync(string requestId, JsonElement? parameters)
    {
        CancelParams req = DeserializeParams(parameters, StdioJsonContext.Default.CancelParams)
            ?? throw new CliUsageException("cancel requires a 'requestId' parameter.");
        if (string.IsNullOrWhiteSpace(req.RequestId))
        {
            throw new CliUsageException("cancel requires a non-empty 'requestId' parameter.");
        }

        bool cancelled = false;
        if (_activeRequests.TryGetValue(req.RequestId, out CancellationTokenSource? targetCts))
        {
            try
            {
                await targetCts.CancelAsync().ConfigureAwait(false);
                cancelled = true;
            }
            catch (ObjectDisposedException)
            {
            }
        }

        CancelResult result = new(req.RequestId, cancelled);
        await WriteResultAsync(requestId, result, StdioJsonContext.Default.CancelResult).ConfigureAwait(false);
    }

    private async Task HandleListVarsAsync(string requestId, JsonElement? parameters)
    {
        ListVarsParams req = DeserializeParams(parameters, StdioJsonContext.Default.ListVarsParams)
            ?? new ListVarsParams();
        int maxLen = Math.Clamp(req.MaxValueLength ?? 240, 32, 16_000);
        IReadOnlyCollection<string> secrets = GetSecrets();

        IReadOnlyDictionary<string, object?> snapshot = _repl.GetNamespace(_repl.State);
        List<VariableSummary> variables = [];
        foreach (KeyValuePair<string, object?> pair in snapshot
                     .Where(static item =>
                         !FrameworkNames.Contains(item.Key) &&
                         item.Key != "prompt" &&
                         !item.Key.StartsWith("__jaz_", StringComparison.Ordinal))
                     .OrderBy(static item => item.Key, StringComparer.Ordinal))
        {
            try
            {
                string typeName = ValueRenderer.TypeName(pair.Value);
                string raw = SecretRedactor.RedactRequired(ValueRenderer.RenderText(pair.Value), secrets);
                bool truncated = raw.Length > maxLen;
                string preview = truncated ? SecretRedactor.Bound(raw, maxLen) : raw;
                variables.Add(new VariableSummary(pair.Key, typeName, preview, truncated));
            }
            catch (Exception exception)
            {
                variables.Add(new VariableSummary(
                    pair.Key,
                    "error",
                    Redact($"<render error: {exception.Message}>"),
                    false));
            }
        }

        await WriteResultAsync(requestId, new ListVarsResult(variables), StdioJsonContext.Default.ListVarsResult)
            .ConfigureAwait(false);
    }

    private async Task HandleInspectVarAsync(
        string requestId,
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        InspectVarParams req = DeserializeParams(parameters, StdioJsonContext.Default.InspectVarParams)
            ?? throw new CliUsageException("inspect_var requires a 'nameOrExpression' parameter.");
        if (string.IsNullOrWhiteSpace(req.NameOrExpression))
        {
            throw new CliUsageException("inspect_var requires a non-empty 'nameOrExpression'.");
        }

        int maxLen = Math.Clamp(req.MaxLength ?? 8_000, 64, 64_000);
        string target = req.NameOrExpression.Trim();
        IReadOnlyCollection<string> secrets = GetSecrets();

        IReadOnlyDictionary<string, object?> snapshot = _repl.GetNamespace(_repl.State);
        if (snapshot.TryGetValue(target, out object? existing))
        {
            JazValue rendered = ValueRenderer.Render(target, existing);
            string redacted = SecretRedactor.RedactRequired(rendered.Text, secrets);
            bool truncated = redacted.Length > maxLen;
            string bounded = truncated ? SecretRedactor.Bound(redacted, maxLen) : redacted;
            await WriteResultAsync(
                    requestId,
                    new InspectVarResult(rendered.Name, rendered.TypeName, bounded, truncated),
                    StdioJsonContext.Default.InspectVarResult)
                .ConfigureAwait(false);
            return;
        }

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string code = target.EndsWith(';') ? target : target + ";";
            (ExecResult execResult, _) = await _repl.ExecuteUserAsync(
                    code,
                    "inspect-" + requestId,
                    cancellationToken)
                .ConfigureAwait(false);
            object? value = execResult switch
            {
                Continue { Exception: null } => _repl.GetNamespace(_repl.State)["_"],
                Continue { Exception: { } ex } => throw ex,
                Return returned => returned.Value,
                Raise raised => throw raised.Exception,
                _ => null
            };
            JazValue rendered = ValueRenderer.Render(target, value);
            string redacted = SecretRedactor.RedactRequired(rendered.Text, secrets);
            bool truncated = redacted.Length > maxLen;
            string bounded = truncated ? SecretRedactor.Bound(redacted, maxLen) : redacted;
            await WriteResultAsync(
                    requestId,
                    new InspectVarResult(rendered.Name, rendered.TypeName, bounded, truncated),
                    StdioJsonContext.Default.InspectVarResult)
                .ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task HandleClearConversationAsync(
        string requestId,
        CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _thread = new JazThread();
            int preserved = _repl.ClearConversation();
            await WriteResultAsync(
                    requestId,
                    new ClearConversationResult(true, preserved),
                    StdioJsonContext.Default.ClearConversationResult)
                .ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task HandleResetVarsAsync(
        string requestId,
        CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _thread = new JazThread();
            int cleared = _repl.ResetVariables();
            await WriteResultAsync(
                    requestId,
                    new ResetVarsResult(true, cleared),
                    StdioJsonContext.Default.ResetVarsResult)
                .ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task HandleListModelsAsync(
        string requestId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ModelDescriptor> models =
            _options.Backend.Equals("copilot", StringComparison.OrdinalIgnoreCase)
                ? await ListCopilotModelsAsync(_llm, cancellationToken).ConfigureAwait(false)
                : [new ModelDescriptor(_options.EffectiveModel, $"{_options.Backend}:{_options.EffectiveModel}")];

        await WriteResultAsync(
                requestId,
                new ListModelsResult(_options.Backend, models),
                StdioJsonContext.Default.ListModelsResult)
            .ConfigureAwait(false);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<IReadOnlyList<ModelDescriptor>> ListCopilotModelsAsync(
        ILlm llm,
        CancellationToken cancellationToken)
    {
        if (llm is not GitHubCopilotLlm copilot)
        {
            return [];
        }

        List<ModelDescriptor> models = [];
        var listed = await copilot.ListModelsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var model in listed)
        {
            models.Add(new ModelDescriptor(model.Id ?? "unknown", model.Name ?? model.Id ?? "unknown"));
        }

        return models;
    }

    private async Task HandleLoadTraceAsync(string requestId, JsonElement? parameters)
    {
        LoadTraceParams req = DeserializeParams(parameters, StdioJsonContext.Default.LoadTraceParams)
            ?? throw new CliUsageException("load_trace requires a 'path' parameter.");

        if (!string.IsNullOrWhiteSpace(req.Content))
        {
            string label = string.IsNullOrWhiteSpace(req.FileName)
                ? "dropped-trace"
                : req.FileName.Trim();
            (string contentFormat, IReadOnlyList<JazTraceEvent> contentEvents) =
                TraceFileLoader.LoadFromContent(req.Content, label, GetSecrets());
            await WriteResultAsync(
                    requestId,
                    new LoadTraceResult(label, contentFormat, contentEvents),
                    StdioJsonContext.Default.LoadTraceResult)
                .ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(req.Path))
        {
            throw new CliUsageException("load_trace requires a non-empty 'path' parameter.");
        }

        (string format, IReadOnlyList<JazTraceEvent> events) = TraceFileLoader.Load(req.Path, GetSecrets());
        await WriteResultAsync(
                requestId,
                new LoadTraceResult(Path.GetFullPath(req.Path), format, events),
                StdioJsonContext.Default.LoadTraceResult)
            .ConfigureAwait(false);
    }

    private async Task HandleShutdownAsync(string requestId)
    {
        Interlocked.Exchange(ref _shutdownRequested, 1);
        CancelAllActive();
        FailAllPendingHostRequests("Shutdown requested.");
        await WriteResultAsync(
                requestId,
                new ShutdownResult(true),
                StdioJsonContext.Default.ShutdownResult)
            .ConfigureAwait(false);
    }

    private async Task<LmCompleteResult> SendLmCompleteAsync(
        LmCompleteParams parameters,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string hostRequestId = "hr-" + Interlocked.Increment(ref _hostRequestSeq).ToString(CultureInfo.InvariantCulture);
        TaskCompletionSource<StdioIncomingMessage> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingHostRequests[hostRequestId] = tcs;

        using CancellationTokenRegistration registration = cancellationToken.Register(
            () => tcs.TrySetCanceled(cancellationToken));

        try
        {
            StdioHostRequest request = new()
            {
                Id = hostRequestId,
                Method = "lm_complete",
                Params = parameters
            };
            await WriteLineAsync(
                JsonSerializer.SerializeToUtf8Bytes(request, StdioJsonContext.Default.StdioHostRequest))
                .ConfigureAwait(false);

            StdioIncomingMessage response = await tcs.Task.ConfigureAwait(false);
            if (response.Error is not null)
            {
                throw VsCodeLmBridgeLlm.MapHostError(response.Error);
            }

            if (response.Result is not JsonElement resultElement)
            {
                throw new ApiResponseValidationException("VS Code host returned an empty lm_complete result.");
            }

            LmCompleteResult? parsed = resultElement.Deserialize(StdioJsonContext.Default.LmCompleteResult);
            return parsed ?? throw new ApiResponseValidationException("VS Code host returned an invalid lm_complete result.");
        }
        finally
        {
            _pendingHostRequests.TryRemove(hostRequestId, out _);
        }
    }

    private void CompleteHostResponse(StdioIncomingMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.Id))
        {
            return;
        }

        if (_pendingHostRequests.TryRemove(message.Id, out TaskCompletionSource<StdioIncomingMessage>? tcs))
        {
            tcs.TrySetResult(message);
        }
    }

    private void CancelAllActive()
    {
        foreach (CancellationTokenSource cts in _activeRequests.Values)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void FailAllPendingHostRequests(string reason)
    {
        foreach (KeyValuePair<string, TaskCompletionSource<StdioIncomingMessage>> pair in _pendingHostRequests)
        {
            if (_pendingHostRequests.TryRemove(pair.Key, out TaskCompletionSource<StdioIncomingMessage>? tcs))
            {
                tcs.TrySetResult(new StdioIncomingMessage
                {
                    Type = "host_response",
                    Id = pair.Key,
                    Error = new StdioError("cancelled", reason)
                });
            }
        }
    }

    private ILlm CreateDefaultLlm(
        CliOptions options,
        Func<LmCompleteParams, CancellationToken, Task<LmCompleteResult>> bridge)
    {
        if (options.Backend.Equals("vscode-lm", StringComparison.OrdinalIgnoreCase))
        {
            return new VsCodeLmBridgeLlm(
                options.EffectiveModel,
                bridge,
                () => _activeRequestId.Value);
        }

        return BackendFactory.Create(options);
    }

    private static async ValueTask<object?> InvokeTypedAsync(
        string typeName,
        InvokeRequest request,
        Hook[] hooks,
        CancellationToken cancellationToken)
    {
        return typeName.ToLowerInvariant() switch
        {
            "int" or "int32" => await Jaz.InvokeAsync(
                    new ReturnType<int>(JazTypeRegistry.Int32),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "long" or "int64" => await Jaz.InvokeAsync(
                    new ReturnType<long>(JazTypeRegistry.Int64),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "double" => await Jaz.InvokeAsync(
                    new ReturnType<double>(JazTypeRegistry.Double),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "decimal" => await Jaz.InvokeAsync(
                    new ReturnType<decimal>(JazTypeRegistry.Decimal),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "bool" or "boolean" => await Jaz.InvokeAsync(
                    new ReturnType<bool>(JazTypeRegistry.Bool),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "string" => await Jaz.InvokeAsync(
                    new ReturnType<string>(JazTypeRegistry.String),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "list" or "ireadonlylist<object?>" => await Jaz.InvokeAsync(
                    new ReturnType<IReadOnlyList<object?>>(JazTypeRegistry.ObjectList),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "dict" or "dictionary" or "ireadonlydictionary<string, object?>" =>
                await Jaz.InvokeAsync(
                        new ReturnType<IReadOnlyDictionary<string, object?>>(
                            JazTypeRegistry.ObjectDictionary),
                        request,
                        cancellationToken,
                        hooks)
                    .ConfigureAwait(false),
            "json" or "jsonnode" => await Jaz.InvokeAsync(
                    new ReturnType<JsonNode>(JazTypeRegistry.JsonNode),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            "object" or "object?" => await Jaz.InvokeAsync(
                    new ReturnType<object?>(JazTypeRegistry.Object),
                    request,
                    cancellationToken,
                    hooks)
                .ConfigureAwait(false),
            _ => throw new CliUsageException(
                $"Unknown return type '{typeName}'. Expected int, long, double, decimal, bool, string, list, dict, json, or object.")
        };
    }

    private void EmitEventSync(JazTraceEvent traceEvent)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(traceEvent, StdioJsonContext.Default.JazTraceEvent);
        _writeGate.Wait();
        try
        {
            _output.Write(bytes);
            _output.Write("\n"u8);
            _output.Flush();
        }
        catch (Exception exception)
        {
            _error.WriteLine($"jaz stdio event write error: {exception.Message}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private Task WriteResultAsync<T>(string id, T result, JsonTypeInfo<T> resultTypeInfo)
    {
        JsonElement element = JsonSerializer.SerializeToElement(result, resultTypeInfo);
        StdioResponse response = new()
        {
            Id = id,
            Result = element
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response, StdioJsonContext.Default.StdioResponse);
        return WriteLineAsync(bytes);
    }

    private Task WriteErrorAsync(string id, string code, string message, string? detail = null)
    {
        StdioResponse response = new()
        {
            Id = id,
            Error = new StdioError(code, Redact(message), detail is null ? null : Redact(detail))
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response, StdioJsonContext.Default.StdioResponse);
        return WriteLineAsync(bytes);
    }

    private async Task WriteLineAsync(byte[] utf8Json)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(utf8Json).ConfigureAwait(false);
            await _output.WriteAsync("\n"u8.ToArray()).ConfigureAwait(false);
            await _output.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static T? DeserializeParams<T>(JsonElement? element, JsonTypeInfo<T> typeInfo)
    {
        if (element is not JsonElement json || json.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        try
        {
            return json.Deserialize(typeInfo);
        }
        catch (JsonException exception)
        {
            throw new CliUsageException($"Invalid parameters: {exception.Message}");
        }
    }

    private long NextSeq() => Interlocked.Increment(ref _seq);

    private void RegisterSecret(string? secret)
    {
        if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 4)
        {
            _knownSecrets[secret] = 0;
        }
    }

    private IReadOnlyCollection<string> GetSecrets() => (IReadOnlyCollection<string>)_knownSecrets.Keys;

    private string Redact(string text) => SecretRedactor.RedactRequired(text, GetSecrets());

    private string BuildLiveVariableSummary()
    {
        const int MaximumPreviewLength = 320;
        const int MaximumSummaryLength = 8_000;
        IReadOnlyCollection<string> secrets = GetSecrets();
        StringBuilder summary = new();
        foreach (KeyValuePair<string, object?> pair in _repl.GetNamespace(_repl.State)
                     .Where(static item =>
                         !FrameworkNames.Contains(item.Key) &&
                         item.Key != "prompt" &&
                         !item.Key.StartsWith("__jaz_", StringComparison.Ordinal))
                     .OrderBy(static item => item.Key, StringComparer.Ordinal))
        {
            string type;
            string preview;
            try
            {
                type = ValueRenderer.TypeName(pair.Value);
                string rendered = ValueRenderer.RenderText(pair.Value);
                string redacted = SecretRedactor.RedactRequired(rendered, secrets);
                preview = redacted.Length > MaximumPreviewLength
                    ? SecretRedactor.Bound(redacted, MaximumPreviewLength)
                    : redacted;
                preview = preview.Replace("\r", "\\r", StringComparison.Ordinal)
                    .Replace("\n", "\\n", StringComparison.Ordinal);
            }
            catch (Exception exception)
            {
                type = "error";
                preview = Redact($"<render error: {exception.Message}>");
            }

            string line = $"{pair.Key} ({type}) = {preview}";
            if (summary.Length + line.Length + 1 > MaximumSummaryLength)
            {
                summary.AppendLine("[...additional variables omitted...]");
                break;
            }

            summary.AppendLine(line);
        }

        return summary.Length == 0
            ? "No user-defined REPL variables are live."
            : summary.ToString().TrimEnd('\r', '\n');
    }

    private static IReadOnlyDictionary<string, object?> CreateMockDictionary(string prompt)
    {
        object value = prompt;
        System.Text.RegularExpressions.Match number =
            System.Text.RegularExpressions.Regex.Match(
                prompt,
                @"-?\d+(?:\.\d+)?",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (number.Success &&
            int.TryParse(number.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            value = parsed;
        }

        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?> { ["answer"] = value });
    }
}
