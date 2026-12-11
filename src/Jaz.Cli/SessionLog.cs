using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jaz;

internal sealed record CliSessionRecord
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    public int? FormatVersion { get; init; }

    public DateTimeOffset Time { get; init; } = DateTimeOffset.UtcNow;

    public string? SessionId { get; init; }

    public string? CurrentDirectory { get; init; }

    public string? RunKind { get; init; }

    public string? SourceFile { get; init; }

    public string? CliVersion { get; init; }

    public string? RuntimeVersion { get; init; }

    public string? Prompt { get; init; }

    public string? Target { get; init; }

    public string? ReturnType { get; init; }

    public string? Code { get; init; }

    public string? Output { get; init; }

    public string? Exception { get; init; }

    public string? Value { get; init; }

    public string? InvokeId { get; init; }

    public string? ParentInvokeId { get; init; }

    public int? Depth { get; init; }

    public int? Iteration { get; init; }

    public string? ModelResponse { get; init; }

    public string? Model { get; init; }

    public long? PromptTokens { get; init; }

    public long? CompletionTokens { get; init; }

    public long? CachedTokens { get; init; }

    public decimal? CostUsd { get; init; }

    public double? DurationSeconds { get; init; }

    public int? StepCount { get; init; }

    public string? Outcome { get; init; }
}

internal sealed class SessionLog : IDisposable
{
    private readonly Lock _sync = new();
    private readonly TextWriter _error;
    private readonly bool _enabled;
    private readonly string? _directory;
    private bool _failed;
    private bool _disposed;

    public SessionLog(
        bool enabled = true,
        TextWriter? error = null,
        string? directory = null)
    {
        _enabled = enabled;
        _error = error ?? TextWriter.Null;
        if (!_enabled)
        {
            return;
        }

        try
        {
            string root = directory ?? GetDefaultDirectory();
            _directory = root;
            Directory.CreateDirectory(root);
            SetOwnerOnlyDirectory(root);
            string localTime = DateTimeOffset.Now.ToString(
                "yyyyMMdd-HHmmss-fff",
                CultureInfo.InvariantCulture);
            string random = RandomNumberGenerator.GetHexString(8).ToLowerInvariant();
            SessionId = $"{localTime}-{random}";
            Path = System.IO.Path.Combine(root, SessionId + ".jsonl");
        }
        catch (Exception exception) when (
            exception is IOException or
                UnauthorizedAccessException or
                System.Security.SecurityException)
        {
            ReportFailure(exception);
        }
    }

    public SessionLog(string path, TextWriter? error = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _enabled = true;
        _error = error ?? TextWriter.Null;
        string? directory = System.IO.Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("The session log path must include a directory.", nameof(path));
        }

        try
        {
            _directory = directory;
            Directory.CreateDirectory(directory);
            SetOwnerOnlyDirectory(directory);
            Path = path;
            SessionId = System.IO.Path.GetFileNameWithoutExtension(path);
        }
        catch (Exception exception) when (
            exception is IOException or
                UnauthorizedAccessException or
                System.Security.SecurityException)
        {
            ReportFailure(exception);
        }
    }

    public string SessionId { get; } = string.Empty;

    public string? Path { get; }

    public bool Enabled => _enabled && !_failed;

    public string? DirectoryPath => _directory;

    public void WriteSession(
        string runKind,
        string? sourceFile = null,
        string? currentDirectory = null)
    {
        Append(new CliSessionRecord
        {
            Type = "session",
            FormatVersion = 1,
            SessionId = SessionId,
            CurrentDirectory = currentDirectory ?? Environment.CurrentDirectory,
            RunKind = runKind,
            SourceFile = sourceFile,
            CliVersion = "1.0",
            RuntimeVersion = Environment.Version.ToString(),
        });
    }

    public void Write(CliSessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        Append(record with
        {
            SessionId = record.SessionId ?? SessionId,
            Time = record.Time
        });
    }

    public void Prompt(string prompt, string? target = null, string? returnType = null) =>
        Append(new CliSessionRecord
        {
            Type = "prompt",
            Prompt = prompt,
            Target = target,
            ReturnType = returnType
        });

    public void CSharp(string code, string? output = null, string? exception = null) =>
        Append(new CliSessionRecord
        {
            Type = "csharp",
            Code = code,
            Output = output,
            Exception = exception
        });

    public void Load(string source) =>
        Append(new CliSessionRecord { Type = "load", SourceFile = source });

    public void Clear() =>
        Append(new CliSessionRecord { Type = "clear" });

    public void TurnFailed(string input, Exception exception) =>
        Append(new CliSessionRecord
        {
            Type = "turn_failed",
            Prompt = input,
            Exception = SafeException(exception)
        });

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
        }
    }

    public static string GetDefaultDirectory() =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".jaz",
            "sessions");

    private void Append(CliSessionRecord record)
    {
        if (!_enabled || _failed || Path is null)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || _failed)
            {
                return;
            }

            try
            {
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(
                    record with
                    {
                        SessionId = record.SessionId ?? SessionId,
                        Time = record.Time
                    },
                    CliJsonContext.Default.CliSessionRecord);
                FileStreamOptions options = new()
                {
                    Mode = FileMode.Append,
                    Access = FileAccess.Write,
                    Share = FileShare.Read,
                    Options = FileOptions.WriteThrough
                };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode =
                        UnixFileMode.UserRead |
                        UnixFileMode.UserWrite;
                }

                using FileStream stream = new(Path, options);
                stream.Write(json);
                stream.Write("\n"u8);
                stream.Flush(flushToDisk: true);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(
                        Path,
                        UnixFileMode.UserRead |
                        UnixFileMode.UserWrite);
                }
            }
            catch (Exception exception) when (
                exception is IOException or
                    UnauthorizedAccessException or
                    System.Security.SecurityException)
            {
                ReportFailure(exception);
            }
        }
    }

    private void ReportFailure(Exception exception)
    {
        if (_failed)
        {
            return;
        }

        _failed = true;
        _error.WriteLine($"jaz: session logging failed: {exception.Message}");
    }

    private static string SafeException(Exception exception) =>
        $"{exception.GetType().Name}: {exception.Message}";

    private static void SetOwnerOnlyDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);
        }
    }
}
