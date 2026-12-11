namespace Jaz;

public enum TracebackDetail
{
    None,
    Message,
    All
}

public sealed record CSharpReplOptions
{
    public TimeSpan ExecutionTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public bool AllowTimeoutPragma { get; init; } = true;

    public bool AllowRaise { get; init; } = true;

    public bool RejectFinishOnPrintedOutput { get; init; } = true;

    public bool EchoLastExpression { get; init; }

    public bool TolerateMarkupAndProse { get; init; }

    public long InstructionLimit { get; init; } = 10_000_000;

    public IReadOnlyList<string> AllowedApiPatterns { get; init; } =
    [
        "Console.*",
        "Convert.*",
        "print",
        "Math.*",
        "string.*",
        "StringBuilder.*",
        "List.*",
        "Array.*",
        "IEnumerable.*",
        "IGrouping.*",
        "Enumerable.*",
        "Dictionary.*",
        "JsonNode.*",
        "Regex.*",
        "Match.*",
        "Group.*",
        "DateTime.*",
        "DateTimeOffset.*",
        "TimeSpan.*",
        "Guid.*",
        "File.*",
        "Directory.*",
        "Path.*",
        "int.*",
        "long.*",
        "double.*",
        "decimal.*",
        "bool.*",
        "char.*",
        "object.*"
    ];

    public IReadOnlyList<string> AllowedReadPaths { get; init; } = [];

    public IReadOnlyList<string> AllowedWritePaths { get; init; } = [];

    public TracebackDetail TracebackDetail { get; init; } = TracebackDetail.All;
}
