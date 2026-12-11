using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Jaz.Repl.Ast;
using Jaz.Repl.Evaluation;
using Jaz.Repl.Parsing;
using Jaz.Repl.Runtime;
using Jaz.Repl.Security;

namespace Jaz;

public sealed class CSharpRepl : IRepl<CSharpReplState>
{
    private readonly CSharpReplOptions _options;
    private readonly RuntimeCatalog _catalog;

    public CSharpRepl(CSharpReplOptions? options = null)
    {
        CSharpReplOptions source = options ?? new CSharpReplOptions();
        if (source.ExecutionTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "The execution timeout must be positive.");
        }

        if (source.InstructionLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "The instruction limit must be positive.");
        }

        _options = source with
        {
            AllowedApiPatterns = Array.AsReadOnly(
                (source.AllowedApiPatterns
                 ?? throw new ArgumentNullException(nameof(options), "Allowed API patterns cannot be null."))
                .ToArray()),
            AllowedReadPaths = Array.AsReadOnly(
                (source.AllowedReadPaths ?? []).ToArray()),
            AllowedWritePaths = Array.AsReadOnly(
                (source.AllowedWritePaths ?? []).ToArray())
        };
        SandboxedFileSystem fileSystem = new(
            _options.AllowedReadPaths,
            _options.AllowedWritePaths,
            Environment.CurrentDirectory);
        _catalog = new RuntimeCatalog(_options.AllowedApiPatterns, fileSystem);
    }

    public string Description => PromptTemplates.CSharpReplDescriptionV1_0;

    public string? HistoryDescription =>
        "The list contains completed REPL turns in chronological order.";

    public CSharpReplState Initialize(ReplInitialization initialization) =>
        new(initialization ?? throw new ArgumentNullException(nameof(initialization)), _catalog);

    public async ValueTask<ExecResult> ExecuteAsync(
        CSharpReplState state,
        string source,
        string codeId,
        CancellationToken cancellationToken = default) =>
        (await ExecuteCapturingOutputAsync(state, source, codeId, cancellationToken).ConfigureAwait(false)).Result;

    public async ValueTask<(ExecResult Result, string Output)> ExecuteCapturingOutputAsync(
        CSharpReplState state,
        string source,
        string codeId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(codeId);

        TimeSpan timeout = _options.ExecutionTimeout;
        ReplProgram program;
        try
        {
            if (_options.AllowTimeoutPragma &&
                TryParseTimeoutPragma(source, out TimeSpan pragmaTimeout))
            {
                timeout = pragmaTimeout;
            }

            program = ParseTolerant(source);
            new ProtectedNameValidator(state.ProtectedNames).Validate(program);
        }
        catch (Exception exception) when (
            exception is CSharpSyntaxException
                or ReplTimeoutPragmaException
                or ReplInputConflictException)
        {
            ExecResult recovered = Recover(exception);
            return (recovered, (recovered as Continue)?.Output ?? string.Empty);
        }

        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ArmTimeout(linked, timeout);
        ExecutionBudget budget = new(_options.InstructionLimit, timeout, linked.Token);
        using ConsoleCapture capture = AsyncLocalConsole.Begin();
        try
        {
            Evaluator evaluator = new(state, budget);
            object? last = await evaluator.EvaluateAsync(program).ConfigureAwait(false);
            string output = CombineOutput(capture);
            if (_options.EchoLastExpression &&
                output.Length == 0 &&
                last is not null and not ReplAwaitable &&
                program.Statements.Count > 0 &&
                program.Statements[^1] is ExpressionStatement)
            {
                output = ValueRenderer.RenderText(last) + Environment.NewLine;
            }

            return (new Continue(output), output);
        }
        catch (ReturnSignal signal)
        {
            if (_options.RejectFinishOnPrintedOutput && capture.HasOutput)
            {
                InvalidEffectException rejection = new(
                    "The script cannot return after it writes nonempty standard output.");
                ExecResult recovered = Recover(rejection, capture);
                return (recovered, CombineOutput(capture));
            }

            state.Root.GetCell("_").Value = signal.Value;
            return (new Return(signal.Value), CombineOutput(capture));
        }
        catch (RaiseSignal signal)
        {
            if (JazExceptions.IsFatal(signal.Exception))
            {
                ExceptionDispatchInfo.Capture(signal.Exception).Throw();
                throw;
            }

            if (!_options.AllowRaise ||
                (_options.RejectFinishOnPrintedOutput && capture.HasOutput))
            {
                Exception exception = _options.AllowRaise
                    ? new InvalidEffectException(
                        "The script cannot raise after it writes nonempty standard output.")
                    : signal.Exception;
                ExecResult recovered = Recover(exception, capture);
                return (recovered, CombineOutput(capture));
            }

            return (new Raise(signal.Exception), CombineOutput(capture));
        }
        catch (Exception exception) when (JazExceptions.IsFatal(exception))
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
        catch (Exception exception)
        {
            ExecResult recovered = Recover(exception, capture);
            return (recovered, CombineOutput(capture));
        }
    }

    private ReplProgram ParseTolerant(string source)
    {
        try
        {
            return new CSharpParser(source).Parse();
        }
        catch (CSharpSyntaxException)
        {
            if (!_options.TolerateMarkupAndProse)
            {
                throw;
            }

            HashSet<string> attempted = new(StringComparer.Ordinal) { source };
            Queue<string> pending = new();
            EnqueueExtractionCandidates(source, pending);
            while (pending.Count > 0 && attempted.Count < 64)
            {
                string candidate = pending.Dequeue();
                if (!attempted.Add(candidate) || string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                try
                {
                    return new CSharpParser(candidate).Parse();
                }
                catch (CSharpSyntaxException)
                {
                    EnqueueExtractionCandidates(candidate, pending);
                }
            }

            throw;
        }
    }

    private static void EnqueueExtractionCandidates(string source, Queue<string> pending)
    {
        pending.Enqueue(CodeFence.Unwrap(source));
        pending.Enqueue(StripXmlWrapperTags(source));
        pending.Enqueue(StripLeadingAndTrailingProse(source));
    }

    private static string StripXmlWrapperTags(string source)
    {
        string text = source.Trim();
        bool changed;
        do
        {
            changed = false;
            if (TryReadOpeningTag(text, out int openEnd, out bool isClosing) &&
                !isClosing)
            {
                text = text[openEnd..].Trim();
                changed = true;
            }

            if (TryReadTrailingClosingTag(text, out int closeStart))
            {
                text = text[..closeStart].TrimEnd();
                changed = true;
            }
        }
        while (changed);

        return text.Trim();
    }

    private static bool TryReadOpeningTag(string text, out int end, out bool isClosing)
    {
        end = 0;
        isClosing = false;
        if (text.Length < 3 || text[0] != '<')
        {
            return false;
        }

        int close = text.IndexOf('>');
        if (close < 2)
        {
            return false;
        }

        isClosing = text[1] == '/';
        if (text[1] is '!' or '?')
        {
            return false;
        }

        int nameStart = isClosing ? 2 : 1;
        if (nameStart >= close || !(char.IsLetter(text[nameStart]) || text[nameStart] == '_'))
        {
            return false;
        }

        end = close + 1;
        return true;
    }

    private static bool TryReadTrailingClosingTag(string text, out int start)
    {
        start = -1;
        if (!text.EndsWith('>'))
        {
            return false;
        }

        int open = text.LastIndexOf('<');
        return open >= 0 &&
               open + 2 < text.Length &&
               text[open + 1] == '/' &&
               (start = open) >= 0;
    }

    private static string StripLeadingAndTrailingProse(string source)
    {
        string[] lines = source.Trim('\r', '\n').Split('\n');
        int start = 0;
        while (start < lines.Length && IsProseLine(lines[start]))
        {
            start++;
        }

        int end = lines.Length;
        while (end > start && IsProseLine(lines[end - 1]))
        {
            end--;
        }

        return string.Join('\n', lines[start..end]).Trim('\r', '\n');
    }

    private static bool IsProseLine(string line)
    {
        string text = line.Trim();
        if (text.Length == 0 ||
            text.StartsWith('#') ||
            text.StartsWith("```", StringComparison.Ordinal) ||
            text.StartsWith("- ", StringComparison.Ordinal) ||
            text.StartsWith("* ", StringComparison.Ordinal) ||
            text[0] == '<')
        {
            return true;
        }

        if (text.EndsWith(':') ||
            (text.Contains(' ', StringComparison.Ordinal) &&
             text[^1] is '.' or '!' or '?'))
        {
            return true;
        }

        return text.IndexOfAny([' ', '(', ')', '[', ']', '{', '}', ';', ',', '=', '.', '\'', '"', '`']) < 0;
    }

    public IReadOnlyDictionary<string, object?> GetNamespace(CSharpReplState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Snapshot();
    }

    public void AddToNamespace(
        CSharpReplState state,
        IReadOnlyDictionary<string, object?> entries)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(entries);
        foreach (KeyValuePair<string, object?> entry in entries)
        {
            if (state.Root.TryGetLocal(entry.Key, out VariableCell? cell))
            {
                cell!.Value = entry.Value;
            }
            else
            {
                state.Root.Declare(entry.Key, entry.Value);
            }
        }
    }

    public void DropFromNamespace(
        CSharpReplState state,
        IEnumerable<string> names,
        IEnumerable<string>? allowMissing = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(names);
        HashSet<string> permitted = allowMissing?.ToHashSet(StringComparer.Ordinal)
            ?? [];
        foreach (string name in names)
        {
            state.Root.Remove(name, permitted.Contains(name));
        }
    }

    public void UpdateHistory(
        CSharpReplState state,
        LlmResponse response,
        ExecResult result)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(result);
        state.AddHistory(result switch
        {
            Continue continueResult => new ReplHistoryEntry(
                response,
                continueResult.Output,
                continueResult.Exception),
            Raise raise => new ReplHistoryEntry(response, string.Empty, raise.Exception),
            Return => new ReplHistoryEntry(response, string.Empty),
            _ => new ReplHistoryEntry(response, string.Empty)
        });
    }

    public async ValueTask<object?> EvaluateInteractiveAsync(
        CSharpReplState state,
        string source,
        CancellationToken cancellationToken = default)
    {
        ExecResult result = await ExecuteAsync(
                state,
                source,
                Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
                cancellationToken)
            .ConfigureAwait(false);
        return result switch
        {
            Return returned => returned.Value,
            Raise raised => ThrowInteractive(raised.Exception),
            Continue { Exception: not null } recoverable => ThrowInteractive(recoverable.Exception),
            Continue => state.Root.GetCell("_").Value,
            _ => null
        };
    }

    internal static bool TryParseTimeoutPragma(string source, out TimeSpan timeout)
    {
        timeout = default;
        int position = 0;
        bool found = false;
        while (position < source.Length)
        {
            while (position < source.Length && char.IsWhiteSpace(source[position]))
            {
                position++;
            }

            if (position >= source.Length)
            {
                break;
            }

            if (source.AsSpan(position).StartsWith("//", StringComparison.Ordinal))
            {
                int end = position + 2;
                while (end < source.Length && source[end] is not '\r' and not '\n')
                {
                    end++;
                }

                string comment = source[(position + 2)..end].Trim();
                if (comment.StartsWith("timeout", StringComparison.Ordinal))
                {
                    if (!comment.StartsWith("timeout:", StringComparison.Ordinal) ||
                        !double.TryParse(
                            comment[8..].Trim(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double seconds) ||
                        !double.IsFinite(seconds) ||
                        seconds <= 0)
                    {
                        throw new ReplTimeoutPragmaException(
                            "The timeout pragma must contain a positive finite number of seconds.");
                    }

                    try
                    {
                        timeout = TimeSpan.FromSeconds(seconds);
                    }
                    catch (Exception exception) when (exception is OverflowException or ArgumentException)
                    {
                        timeout = TimeSpan.MaxValue;
                    }

                    found = true;
                }

                position = end;
                continue;
            }

            if (source.AsSpan(position).StartsWith("/*", StringComparison.Ordinal))
            {
                int close = source.IndexOf("*/", position + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    throw new ReplTimeoutPragmaException("The leading comment is not closed.");
                }

                position = close + 2;
                continue;
            }

            break;
        }

        return found;
    }

    private Continue Recover(Exception exception, ConsoleCapture? capture = null)
    {
        string output = capture is null
            ? FormatExecutionException(exception)
            : CombineOutput(capture, exception);
        return new Continue(output, exception);
    }

    private string FormatExecutionException(Exception exception)
    {
        if (_options.TracebackDetail == TracebackDetail.None)
        {
            return exception.Message;
        }

        string name = ExceptionName(exception);
        string text = _options.TracebackDetail == TracebackDetail.Message
            ? exception.Message
            : $"{name}: {exception.Message}";
        if (exception.InnerException is not null && _options.TracebackDetail == TracebackDetail.All)
        {
            text += Environment.NewLine + "Caused by: " + ExceptionName(exception.InnerException) +
                ": " + exception.InnerException.Message;
        }

        return text;
    }

    private string CombineOutput(ConsoleCapture capture, Exception? exception = null)
    {
        StringBuilder result = new();
        result.Append(capture.Output);
        result.Append(capture.Error);
        if (exception is not null)
        {
            if (result.Length > 0 && result[^1] is not ('\r' or '\n'))
            {
                result.AppendLine();
            }

            result.AppendLine(FormatExecutionException(exception));
        }

        return result.ToString();
    }

    private static void ArmTimeout(CancellationTokenSource source, TimeSpan timeout)
    {
        if (timeout > TimeSpan.FromMilliseconds(uint.MaxValue - 1))
        {
            return;
        }

        source.CancelAfter(timeout);
    }

    private static object? ThrowInteractive(Exception exception)
    {
        ExceptionDispatchInfo.Capture(exception).Throw();
        throw exception;
    }

    private static string ExceptionName(Exception exception) => exception switch
    {
        CSharpSyntaxException => nameof(CSharpSyntaxException),
        ReplTimeoutPragmaException => nameof(ReplTimeoutPragmaException),
        ReplInputConflictException => nameof(ReplInputConflictException),
        FileAccessDeniedException => nameof(FileAccessDeniedException),
        IterationLimitExhaustedException => nameof(IterationLimitExhaustedException),
        InvalidEffectException => nameof(InvalidEffectException),
        InvalidOperationException => nameof(InvalidOperationException),
        ArgumentException => nameof(ArgumentException),
        FormatException => nameof(FormatException),
        InvalidCastException => nameof(InvalidCastException),
        OverflowException => nameof(OverflowException),
        DivideByZeroException => nameof(DivideByZeroException),
        NullReferenceException => nameof(NullReferenceException),
        IndexOutOfRangeException => nameof(IndexOutOfRangeException),
        KeyNotFoundException => nameof(KeyNotFoundException),
        IOException => nameof(IOException),
        TimeoutException => nameof(TimeoutException),
        JazException => nameof(JazException),
        _ => nameof(Exception)
    };

}
