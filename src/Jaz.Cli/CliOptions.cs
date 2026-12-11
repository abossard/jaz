namespace Jaz;

internal sealed record CliOptions
{
    public string Backend { get; init; } = "copilot";

    public string? Model { get; init; }

    public Uri? Endpoint { get; init; }

    public string? ApiKey { get; init; }

    public decimal? MaxCost { get; init; }

    public int? MaxIterations { get; init; }

    public bool Plain { get; init; }

    public bool NoSave { get; init; }

    public bool ServeStdio { get; init; }

    public string? Command { get; init; }

    public string? ScriptFile { get; init; }

    public bool Help { get; init; }

    internal bool BackendSpecified { get; init; }

    internal bool ModelSpecified { get; init; }

    internal string EffectiveModel => !string.IsNullOrWhiteSpace(Model)
        ? Model
        : Backend.ToLowerInvariant() switch
        {
            "copilot" => "auto",
            "vscode-lm" => "auto",
            "mock" => "mock",
            _ => "gpt-5-mini",
        };

    public CliOptions ApplySettings(JazSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return this with
        {
            Backend = BackendSpecified ? Backend : settings.Backend,
            Model = ModelSpecified ? Model : settings.Model,
        };
    }

    public CliOptions NormalizeEnvironment()
    {
        if (!Backend.Equals("foundry", StringComparison.OrdinalIgnoreCase) ||
            Endpoint is not null)
        {
            return this with { Backend = Backend.ToLowerInvariant() };
        }

        string? candidate = FirstNonWhiteSpace(
            Environment.GetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT"),
            Environment.GetEnvironmentVariable("AZURE_AI_FOUNDRY_ENDPOINT"),
            Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT"));
        return candidate is null
            ? this with { Backend = Backend.ToLowerInvariant() }
            : this with
            {
                Backend = "foundry",
                Endpoint = OptionParser.ParseEndpoint(candidate, "environment endpoint")
            };
    }

    public override string ToString() =>
        $"<CliOptions backend=\"{Backend}\" model=\"{EffectiveModel}\" redacted>";

    private static string? FirstNonWhiteSpace(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
}
