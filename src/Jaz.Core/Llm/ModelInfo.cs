namespace Jaz;

public sealed record ModelInfo(
    string? Name = null,
    int? MaxInputTokens = null,
    bool CanReportCost = false);
