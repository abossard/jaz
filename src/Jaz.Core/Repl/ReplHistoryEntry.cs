namespace Jaz;

public sealed record ReplHistoryEntry(
    LlmResponse LlmResponse,
    string Output,
    Exception? Exception = null);
