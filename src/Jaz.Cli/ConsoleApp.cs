using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Jaz;

internal sealed class ConsoleApp : IAsyncDisposable
{
    private static readonly string[] FrameworkNames =
    [
        "gather",
        "ainvoke",
        "invoke",
        "__history__",
        "__jaz_mock_host_dictionary"
    ];

    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly Func<CliOptions, ILlm> _backendFactory;
    private readonly Func<string, CancellationToken, ValueTask<bool>>? _clipboardFactory;
    private readonly bool _interactive;
    private readonly bool? _interactiveOverride;
    private readonly SessionLog _sessionLog;
    private readonly CliTraceHook _trace;
    private readonly List<Hook> _invokeHooks = [];
    private readonly CommandRouter _commands;
    private bool _csharpMode;
    private bool _initialized;
    private bool _exitRequested;
    private ILlm? _llm;
    private SharedCSharpRepl? _repl;
    private JazThread _thread = new();
    private IDisposable? _traceActivation;

    public ConsoleApp(
        CliOptions options,
        TextReader input,
        TextWriter output,
        Func<CliOptions, ILlm>? backendFactory = null,
        TextWriter? error = null,
        bool? interactive = null,
        string? sessionDirectory = null,
        Func<string, CancellationToken, ValueTask<bool>>? clipboardFactory = null)
    {
        Options = (options ?? throw new ArgumentNullException(nameof(options)))
            .NormalizeEnvironment();
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _error = error ?? output;
        _backendFactory = backendFactory ?? BackendFactory.Create;
        _clipboardFactory = clipboardFactory;
        _interactiveOverride = interactive;
        _interactive = interactive ?? (
            ReferenceEquals(input, Console.In) &&
            !Console.IsInputRedirected);
        Style = new AnsiStyle(output, Options.Plain, _interactive);
        _sessionLog = new SessionLog(
            !Options.NoSave,
            _error,
            sessionDirectory);
        _trace = new CliTraceHook(_sessionLog);
        _commands = new CommandRouter(this);
        if (Options.MaxCost is decimal maximumCost)
        {
            _invokeHooks.Add(new BudgetPool(maximumCostUsd: maximumCost));
        }

        if (Options.MaxIterations is int iterations)
        {
            _invokeHooks.Add(new IterationLimit(iterations));
        }
    }

    internal CliOptions Options { get; private set; }

    internal SharedCSharpRepl Repl =>
        _repl ?? throw new InvalidOperationException("The CLI session has not started.");

    internal AnsiStyle Style { get; }

    internal TextWriter Output => _output;

    internal TextWriter Error => _error;

    internal TextReader Input => _input;

    internal bool Interactive => _interactive;

    internal CliTraceHook Trace => _trace;

    internal SessionLog SessionLog => _sessionLog;

    internal ILlm Llm =>
        _llm ?? throw new InvalidOperationException("The CLI backend has not started.");

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (Options.ScriptFile is not null &&
                Options.Command is not null)
            {
                throw new CliUsageException("-c cannot be combined with a script file.");
            }

            Initialize();
            if (Options.Command is not null)
            {
                _sessionLog.WriteSession("one-shot");
                return await ProcessOneShotAsync(Options.Command, cancellationToken)
                    .ConfigureAwait(false)
                    ? 0
                    : 1;
            }

            if (Options.ScriptFile is not null)
            {
                _sessionLog.WriteSession(
                    "script",
                    Path.GetFullPath(Options.ScriptFile));
                return await RunFileAsync(Options.ScriptFile, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (_interactive)
            {
                _sessionLog.WriteSession("interactive");
                return await RunInteractiveAsync(cancellationToken).ConfigureAwait(false);
            }

            _sessionLog.WriteSession("pipe");
            return await RunScriptAsync(_input, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sessionLog.Dispose();
            _traceActivation?.Dispose();
            _traceActivation = null;
            await BackendFactory.DisposeAsync(_llm).ConfigureAwait(false);
            _llm = null;
        }
    }

    public static Task<int> RunAsync(
        CliOptions options,
        TextReader input,
        TextWriter output,
        Func<CliOptions, ILlm>? backendFactory = null,
        bool? interactive = null,
        CancellationToken cancellationToken = default)
    {
        ConsoleApp app = new(
            options,
            input,
            output,
            backendFactory,
            output,
            interactive);
        return app.RunAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _sessionLog.Dispose();
        _traceActivation?.Dispose();
        _traceActivation = null;
        await BackendFactory.DisposeAsync(_llm).ConfigureAwait(false);
        _llm = null;
        GC.SuppressFinalize(this);
    }

    internal async ValueTask<bool> ExecuteAsync(
        string input,
        bool scriptMode,
        bool? csharpMode = null,
        CancellationToken cancellationToken = default)
    {
        ParsedInput parsed = InputParser.Parse(
            input,
            scriptMode,
            csharpMode ?? _csharpMode);
        return parsed.Kind switch
        {
            CliInputKind.Empty => true,
            CliInputKind.Invalid => throw new CliUsageException(parsed.Content),
            CliInputKind.Command => await _commands.ExecuteAsync(
                    parsed.Content,
                    cancellationToken)
                .ConfigureAwait(false),
            CliInputKind.Toggle => await HandleToggleAsync(
                    parsed.Content,
                    cancellationToken)
                .ConfigureAwait(false),
            CliInputKind.CSharp => await HandleCSharpAsync(
                    parsed.Content,
                    cancellationToken)
                .ConfigureAwait(false),
            CliInputKind.Inspect => await HandleInspectAsync(
                    parsed.Content,
                    cancellationToken)
                .ConfigureAwait(false),
            CliInputKind.TypedCapture => await HandleAgentAsync(
                    parsed.Content,
                    parsed.Target!,
                    parsed.TypeName!,
                    cancellationToken)
                .ConfigureAwait(false),
            CliInputKind.Capture => await HandleAgentAsync(
                    parsed.Content,
                    parsed.Target!,
                    null,
                    cancellationToken)
                .ConfigureAwait(false),
            CliInputKind.Agent => await HandleAgentAsync(
                    parsed.Content,
                    null,
                    null,
                    cancellationToken)
                .ConfigureAwait(false),
            _ => true
        };
    }

    internal async ValueTask SwitchBackendAsync(
        string backend,
        CancellationToken cancellationToken)
    {
        string normalized = backend.ToLowerInvariant();
        if (normalized is not ("copilot" or "foundry" or "mock"))
        {
            throw new CliUsageException("Backend must be copilot, foundry, or mock.");
        }

        CliOptions updated = Options with
        {
            Backend = normalized,
            ApiKey = normalized == "foundry" ? Options.ApiKey : null,
            Endpoint = normalized == "foundry" ? Options.Endpoint : null
        };
        await ReplaceBackendAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask SwitchModelAsync(
        string model,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new CliUsageException("A model ID is required.");
        }

        await ReplaceBackendAsync(
                Options with { Model = model },
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal async ValueTask SwitchEndpointAsync(
        Uri endpoint,
        CancellationToken cancellationToken)
    {
        await ReplaceBackendAsync(
                Options with
                {
                    Backend = Options.Backend,
                    Endpoint = endpoint
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal async ValueTask<IReadOnlyList<string>> ListModelsAsync(
        CancellationToken cancellationToken)
    {
        if (Llm is GitHubCopilotLlm copilot)
        {
            return (await copilot.ListModelsAsync(cancellationToken)
                    .ConfigureAwait(false))
                .Select(static model => $"{model.Id} · {model.Name}")
                .ToArray();
        }

        throw new CliUsageException(
            "/model without an ID is available only for the copilot backend.");
    }

    internal async ValueTask LoginCopilotAsync(CancellationToken cancellationToken)
    {
        if (Llm is GitHubCopilotLlm copilot)
        {
            _ = await copilot.ListModelsAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        GitHubCopilotLlm temporary = BackendFactory.CreateCopilot(
            Options with
            {
                Backend = "copilot",
                Endpoint = null,
                ApiKey = null
            });
        await using (temporary.ConfigureAwait(false))
        {
            _ = await temporary.ListModelsAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal async ValueTask<string?> ReadSecretAsync(CancellationToken cancellationToken)
    {
        if (ReferenceEquals(_input, Console.In) &&
            !Console.IsInputRedirected)
        {
            StringBuilder secret = new();
            while (!cancellationToken.IsCancellationRequested)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    _output.WriteLine();
                    return secret.ToString();
                }

                if (key.Key == ConsoleKey.Backspace && secret.Length > 0)
                {
                    secret.Length--;
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    secret.Append(key.KeyChar);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        return await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
    }

    internal void ClearConversation()
    {
        _thread = new JazThread();
        _sessionLog.Clear();
    }

    internal void WriteHelp()
    {
        _output.WriteLine(OptionParser.Usage);
        _output.WriteLine();
        _output.WriteLine("Modes: text (>), C# (cs>). Use ! to toggle; !code runs code immediately.");
        _output.WriteLine("Agent: prompt, % prompt, x <- prompt, x: int <- prompt, int x <- prompt");
        _output.WriteLine("Inspect: ?expression");
        _output.WriteLine(
            "/help /backend /model /endpoint /login /logout /vars /steps /copy /clear /load /sessions /exit");
        _output.WriteLine($"Backend: {Options.Backend} · model: {Options.EffectiveModel}");
    }

    internal void WriteVars()
    {
        IReadOnlyDictionary<string, object?> values = Repl.GetNamespace(Repl.State);
        foreach (KeyValuePair<string, object?> variable in values
                     .Where(static pair =>
                         !FrameworkNames.Contains(pair.Key) &&
                         pair.Key != "prompt" &&
                         !pair.Key.StartsWith(
                             "__jaz_mock_result_",
                             StringComparison.Ordinal))
                     .OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            JazValue description = ValueRenderer.Render(variable.Key, variable.Value);
            _output.WriteLine(
                $"{description.Name} ({description.TypeName}): {description.Text}");
        }
    }

    internal void LoadSession(string path)
    {
        SessionReader reader = new(
            Path.GetDirectoryName(path) ?? SessionLog.GetDefaultDirectory());
        IReadOnlyDictionary<string, object?> values = reader.BuildValues(reader.Read(path));
        Repl.AddToNamespace(Repl.State, values);
        _sessionLog.Load(path);
        _output.WriteLine(
            $"Loaded {values.Count} saved value{(values.Count == 1 ? string.Empty : "s")}.");
    }

    internal async ValueTask<bool> CopyAsync(
        string text,
        CancellationToken cancellationToken)
    {
        if (_clipboardFactory is not null)
        {
            return await _clipboardFactory(text, cancellationToken).ConfigureAwait(false);
        }

        if (!ReferenceEquals(_output, Console.Out) &&
            _interactiveOverride is not true)
        {
            return true;
        }

        bool copied = await Clipboard.CopyAsync(text, cancellationToken).ConfigureAwait(false);
        if (!copied && Style.Enabled)
        {
            _output.Write(Clipboard.CreateOsc52(text));
            copied = true;
        }

        return copied;
    }

    internal void RequestExit() => _exitRequested = true;

    private void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _llm = _backendFactory(Options);
        _repl = new SharedCSharpRepl();
        Jaz.Configure(new JazConfig(_llm, _repl, new CodeOnlyProtocol()));
        _traceActivation = _trace.Activate();
        _initialized = true;
    }

    private async Task<int> RunInteractiveAsync(CancellationToken cancellationToken)
    {
        while (!_exitRequested)
        {
            _output.Write(Style.Prompt(_csharpMode ? "cs> " : "> "));
            _output.Flush();
            string? line = await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            try
            {
                _ = await ExecuteAsync(
                        line,
                        scriptMode: false,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
                _sessionLog.TurnFailed(line, exception);
            }
        }

        return 0;
    }

    private async Task<int> RunFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            await using FileStream stream = new(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            using StreamReader reader = new(stream);
            return await RunScriptAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            ReportError(exception);
            return 1;
        }
    }

    private async Task<int> RunScriptAsync(
        TextReader reader,
        CancellationToken cancellationToken)
    {
        string? line;
        int number = 0;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                bool success = await ExecuteAsync(
                        line,
                        scriptMode: true,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                if (!success)
                {
                    return 1;
                }

                if (_exitRequested)
                {
                    return 0;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
                _sessionLog.TurnFailed($"line {number}: {line}", exception);
                return 1;
            }
        }

        return 0;
    }

    private async Task<bool> ProcessOneShotAsync(
        string command,
        CancellationToken cancellationToken)
    {
        try
        {
            bool scriptMode = LooksLikeCSharpOneShot(command);
            return await ExecuteAsync(
                    command,
                    scriptMode,
                    csharpMode: false,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ReportError(exception);
            _sessionLog.TurnFailed(command, exception);
            return false;
        }
    }

    private async ValueTask<bool> HandleToggleAsync(
        string code,
        CancellationToken cancellationToken)
    {
        _csharpMode = !_csharpMode;
        if (code.Length == 0)
        {
            return true;
        }

        return _csharpMode
            ? await HandleCSharpAsync(code, cancellationToken).ConfigureAwait(false)
            : await HandleAgentAsync(code, null, null, cancellationToken)
                .ConfigureAwait(false);
    }

    private async ValueTask<bool> HandleCSharpAsync(
        string code,
        CancellationToken cancellationToken)
    {
        ExecResult result = await Repl.ExecuteAsync(
                Repl.State,
                code,
                Guid.NewGuid().ToString("N"),
                cancellationToken)
            .ConfigureAwait(false);
        (bool succeeded, object? value, string? output) = HandleExecResult(
            result,
            code);
        _sessionLog.CSharp(
            code,
            output,
            result is Continue { Exception: not null } continuation
                ? SafeException(continuation.Exception!)
                : result is Raise raised
                    ? SafeException(raised.Exception)
                    : null);
        if (!string.IsNullOrEmpty(output))
        {
            _output.Write(output);
            if (!output.EndsWith('\n'))
            {
                _output.WriteLine();
            }
        }

        if (!succeeded)
        {
            return false;
        }

        if (result is Return returned)
        {
            WriteValue(returned.Value);
        }
        else if (result is Continue &&
                 string.IsNullOrEmpty(output) &&
                 LooksLikeExpression(code))
        {
            WriteValue(value);
        }

        return true;
    }

    private async ValueTask<bool> HandleInspectAsync(
        string expression,
        CancellationToken cancellationToken)
    {
        ExecResult result = await Repl.ExecuteAsync(
                Repl.State,
                expression.EndsWith(';') ? expression : expression + ";",
                Guid.NewGuid().ToString("N"),
                cancellationToken)
            .ConfigureAwait(false);
        object? value = result switch
        {
            Continue { Exception: null } => Repl.GetNamespace(Repl.State)["_"],
            Continue continuation => throw continuation.Exception!,
            Return returned => returned.Value,
            Raise raised => throw raised.Exception,
            _ => null
        };
        JazValue rendered = ValueRenderer.Render(expression, value);
        _output.WriteLine(
            $"{rendered.Name} ({rendered.TypeName}): {rendered.Text}");
        return true;
    }

    private async ValueTask<bool> HandleAgentAsync(
        string prompt,
        string? target,
        string? typeName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            throw new CliUsageException("An agent prompt is required.");
        }

        _sessionLog.Prompt(prompt, target, typeName);
        if (Options.Backend.Equals("mock", StringComparison.OrdinalIgnoreCase) &&
            typeName is not null &&
            (typeName.Equals("dict", StringComparison.OrdinalIgnoreCase) ||
             typeName.Equals("dictionary", StringComparison.OrdinalIgnoreCase) ||
             typeName.Equals(
                 "ireadonlydictionary<string, object?>",
                 StringComparison.OrdinalIgnoreCase)))
        {
            Repl.AddToNamespace(
                Repl.State,
                new Dictionary<string, object?>
                {
                    ["__jaz_mock_host_dictionary"] = CreateMockDictionary(prompt)
                });
        }

        Dictionary<string, object?> inputs = new(StringComparer.Ordinal)
        {
            ["prompt"] = prompt
        };
        Dictionary<string, object?> metadata = new(StringComparer.Ordinal)
        {
            ["cli_prompt"] = prompt
        };
        if (target is not null)
        {
            metadata["cli_target"] = target;
        }

        if (typeName is not null)
        {
            metadata["cli_return_type"] = typeName;
        }

        InvokeRequest request = new(
            inputs,
            _thread,
            metadata: metadata);
        object? answer;
        answer = typeName is null
                ? await Jaz.InvokeAsync(
                        request,
                        cancellationToken,
                        _invokeHooks.ToArray())
                    .ConfigureAwait(false)
                : await InvokeTypedAsync(
                        typeName,
                        request,
                        cancellationToken)
                    .ConfigureAwait(false);

        if (target is null)
        {
            _output.WriteLine(
                Style.Answer("=> " + ValueRenderer.RenderText(answer)));
            CliInvocationTrace? root = _trace.LastRoot;
            if (root is not null)
            {
                double elapsed = root.Ended is DateTimeOffset end
                    ? (end - root.Started).TotalSeconds
                    : 0;
                _output.WriteLine(
                    $"{root.Steps.Count} steps · {elapsed.ToString("0.0", CultureInfo.InvariantCulture)}s");
            }
        }
        else
        {
            Repl.AddToNamespace(
                Repl.State,
                new Dictionary<string, object?> { [target] = answer });
            JazValue rendered = ValueRenderer.Render(target, answer);
            _output.WriteLine(
                Style.Typed($"{target} = {rendered.Text}"));
        }

        return true;
    }

    private async ValueTask<object?> InvokeTypedAsync(
        string typeName,
        InvokeRequest request,
        CancellationToken cancellationToken)
    {
        Hook[] hooks = _invokeHooks.ToArray();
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

    private async ValueTask ReplaceBackendAsync(
        CliOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ILlm replacement = _backendFactory(options);
        ILlm old = Llm;
        Jaz.Configure(new ConfigOverride(llm: replacement));
        _llm = replacement;
        Options = options;
        if (!ReferenceEquals(old, replacement))
        {
            await BackendFactory.DisposeAsync(old).ConfigureAwait(false);
        }
    }

    private (bool Succeeded, object? Value, string? Output) HandleExecResult(
        ExecResult result,
        string code)
    {
        switch (result)
        {
            case Continue { Exception: not null } continuation:
                throw continuation.Exception;
            case Continue continuation:
                return (
                    true,
                    Repl.GetNamespace(Repl.State)["_"],
                    continuation.Output);
            case Return returned:
                return (true, returned.Value, null);
            case Raise raised:
                throw raised.Exception;
            default:
                throw new InvalidOperationException($"The C# source '{code}' produced an unknown result.");
        }
    }

    private void WriteValue(object? value)
    {
        _output.WriteLine(ValueRenderer.RenderText(value));
    }

    private void ReportError(Exception exception)
    {
        _error.WriteLine(Style.Error($"jaz: {exception.Message}"));
    }

    private static string SafeException(Exception exception) =>
        $"{exception.GetType().Name}: {exception.Message}";

    private static bool LooksLikeExpression(string code)
    {
        string text = code.Trim();
        if (text.Length == 0 ||
            text.Contains('\n', StringComparison.Ordinal) ||
            text.Contains('\r', StringComparison.Ordinal))
        {
            return false;
        }

        text = text.TrimEnd();
        if (text.EndsWith(';'))
        {
            text = text[..^1].TrimEnd();
        }

        int lastStatement = text.LastIndexOf(';');
        if (lastStatement >= 0)
        {
            text = text[(lastStatement + 1)..].TrimStart();
        }

        if (text.Length == 0 ||
            text.Contains('{') ||
            text.Contains('}'))
        {
            return false;
        }

        string[] statementPrefixes =
        [
            "var ",
            "int ",
            "long ",
            "double ",
            "decimal ",
            "bool ",
            "string ",
            "object ",
            "if ",
            "for ",
            "foreach ",
            "while ",
            "do ",
            "try ",
            "return ",
            "throw "
        ];
        return !statementPrefixes.Any(prefix =>
            text.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static bool LooksLikeCSharpOneShot(string command)
    {
        string text = command.TrimStart();
        if (text.Length == 0 ||
            text.StartsWith('/') ||
            text.StartsWith('%') ||
            text.StartsWith('?') ||
            text.StartsWith('!') ||
            text.Contains("<-", StringComparison.Ordinal))
        {
            return false;
        }

        if (text.Contains(';') ||
            text.Contains('{') ||
            text.Contains('}') ||
            text.StartsWith("var ", StringComparison.Ordinal) ||
            text.StartsWith("Console.", StringComparison.Ordinal) ||
            text.StartsWith("Math.", StringComparison.Ordinal) ||
            text.StartsWith("new ", StringComparison.Ordinal) ||
            text.Contains(" = ", StringComparison.Ordinal))
        {
            return true;
        }

        bool hasOperator = text.IndexOfAny(['+', '-', '*', '/', '%', '<', '>']) >= 0;
        bool startsWithLiteral =
            char.IsDigit(text[0]) ||
            text[0] is '"' or '\'' or '(';
        bool isBooleanOrNull =
            text is "true" or "false" or "null";
        return (hasOperator && startsWithLiteral) ||
               isBooleanOrNull ||
               (startsWithLiteral &&
                (text[0] is '"' or '\'' ||
                 double.TryParse(
                     text,
                     NumberStyles.Float,
                     CultureInfo.InvariantCulture,
                     out _)));
    }

    private static IReadOnlyDictionary<string, object?> CreateMockDictionary(
        string prompt)
    {
        string key = "answer";
        object value;
        System.Text.RegularExpressions.Match number =
            System.Text.RegularExpressions.Regex.Match(
                prompt,
                @"-?\d+(?:\.\d+)?",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (number.Success &&
            int.TryParse(
                number.Value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int parsed))
        {
            value = parsed;
        }
        else
        {
            value = prompt;
        }

        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?> { [key] = value });
    }
}
