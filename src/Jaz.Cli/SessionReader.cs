using System.Text.Json;

namespace Jaz;

internal sealed record SessionSummary(
    string Id,
    string Path,
    DateTimeOffset Started,
    string CurrentDirectory,
    string? FirstPrompt);

internal sealed class SessionReader
{
    private readonly string _directory;

    public SessionReader(string? directory = null)
    {
        _directory = directory ?? SessionLog.GetDefaultDirectory();
    }

    public IReadOnlyList<CliSessionRecord> Read(string id)
    {
        string path = ResolvePath(id);
        List<CliSessionRecord> records = [];
        using StreamReader reader = new(
            new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite));
        while (reader.ReadLine() is string line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            try
            {
                CliSessionRecord? record = JsonSerializer.Deserialize(
                    line,
                    CliJsonContext.Default.CliSessionRecord);
                if (record is not null)
                {
                    records.Add(record);
                }
            }
            catch (JsonException) when (reader.EndOfStream)
            {
                break;
            }
        }

        return records;
    }

    public IReadOnlyList<SessionSummary> List(string? currentDirectory = null)
    {
        if (!Directory.Exists(_directory))
        {
            return Array.Empty<SessionSummary>();
        }

        string expectedDirectory = System.IO.Path.GetFullPath(
            currentDirectory ?? Environment.CurrentDirectory);
        List<SessionSummary> sessions = [];
        foreach (string path in Directory.EnumerateFiles(_directory, "*.jsonl"))
        {
            try
            {
                IReadOnlyList<CliSessionRecord> records = Read(path);
                CliSessionRecord? header = records.FirstOrDefault(
                    static record => record.Type == "session");
                if (header?.CurrentDirectory is null ||
                    !PathEquals(header.CurrentDirectory, expectedDirectory))
                {
                    continue;
                }

                CliSessionRecord? firstPrompt = records.FirstOrDefault(
                    static record => record.Type is "prompt" or "invoke");
                sessions.Add(new SessionSummary(
                    System.IO.Path.GetFileNameWithoutExtension(path),
                    path,
                    header.Time,
                    header.CurrentDirectory,
                    firstPrompt?.Prompt));
            }
            catch (Exception exception) when (
                exception is IOException or
                    UnauthorizedAccessException or
                    JsonException or
                    InvalidOperationException)
            {
            }
        }

        return sessions
            .OrderByDescending(static session => session.Started)
            .ToArray();
    }

    public IReadOnlyDictionary<string, object?> BuildValues(
        IReadOnlyList<CliSessionRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        Dictionary<string, object?> values = new(StringComparer.Ordinal);
        List<CliSessionRecord> roots = records
            .Where(static record =>
                record.Type == "invoke" &&
                record.ParentInvokeId is null)
            .ToList();
        for (int index = 0; index < roots.Count; index++)
        {
            CliSessionRecord root = roots[roots.Count - index - 1];
            string name = index == 0 ? "prev" : "prev" + (index + 1);
            values[name] = BuildInvokeValue(root, records);
        }

        return values;
    }

    public string ResolvePath(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        string candidate = id;
        if (!System.IO.Path.IsPathFullyQualified(candidate) &&
            candidate.IndexOfAny(
                [System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar]) < 0)
        {
            if (!candidate.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                candidate += ".jsonl";
            }

            candidate = System.IO.Path.Combine(_directory, candidate);
        }

        string fullPath = System.IO.Path.GetFullPath(candidate);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Session '{id}' was not found.", fullPath);
        }

        return fullPath;
    }

    private static object? BuildInvokeValue(
        CliSessionRecord invoke,
        IReadOnlyList<CliSessionRecord> records)
    {
        string? invokeId = invoke.InvokeId;
        CliSessionRecord? end = records.LastOrDefault(record =>
            record.Type == "invoke_end" &&
            record.InvokeId == invokeId);
        List<object?> steps = records
            .Where(record =>
                record.Type == "step" &&
                record.InvokeId == invokeId)
            .Select(static record => (object?)new Dictionary<string, object?>
            {
                ["iteration"] = record.Iteration,
                ["code"] = record.Code,
                ["modelResponse"] = record.ModelResponse,
                ["output"] = record.Output,
                ["exception"] = record.Exception,
                ["model"] = record.Model,
                ["promptTokens"] = record.PromptTokens,
                ["completionTokens"] = record.CompletionTokens,
                ["cachedTokens"] = record.CachedTokens,
                ["costUsd"] = record.CostUsd
            })
            .ToList();
        List<object?> children = records
            .Where(record =>
                record.Type == "invoke" &&
                record.ParentInvokeId == invokeId)
            .Select(record => BuildInvokeValue(record, records))
            .Where(static value => value is not null)
            .ToList();
        return new Dictionary<string, object?>
        {
            ["id"] = invokeId,
            ["prompt"] = invoke.Prompt,
            ["target"] = invoke.Target,
            ["returnType"] = invoke.ReturnType,
            ["answer"] = end?.Value,
            ["outcome"] = end?.Outcome,
            ["durationSeconds"] = end?.DurationSeconds,
            ["steps"] = steps,
            ["children"] = children
        };
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(
            System.IO.Path.TrimEndingDirectorySeparator(left),
            System.IO.Path.TrimEndingDirectorySeparator(right),
            OperatingSystem.IsWindows() ||
            OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
}
