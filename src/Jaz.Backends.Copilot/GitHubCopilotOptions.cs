using Microsoft.Copilot;

namespace Jaz;

public sealed class GitHubCopilotOptions
{
    public GitHubCopilotOptions()
    {
    }

    public GitHubCopilotOptions(string model)
    {
        Model = model;
    }

    public string Model { get; init; } = string.Empty;

    public string? GitHubToken { get; init; }

    public string? BaseDirectory { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(600);

    public bool ReuseSession { get; init; }

    public string? ReasoningEffort { get; init; }

    public RetryPolicy? RetryPolicy { get; init; }

    public RuntimeConnection? RuntimeConnection { get; init; }

    public Func<string, RuntimeConnection>? RuntimeConnectionFactory { get; init; }
}
