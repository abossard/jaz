namespace Jaz;

public sealed class CodeOnlyProtocol : IProtocol
{
    public CodeOnlyProtocol(
        int maximumInputLength = StringAbbreviator.DefaultMaximumLength,
        int maximumObservationLength = StringAbbreviator.DefaultMaximumLength)
    {
        if (maximumInputLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumInputLength));
        }

        if (maximumObservationLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumObservationLength));
        }

        MaximumInputLength = maximumInputLength;
        MaximumObservationLength = maximumObservationLength;
    }

    public int MaximumInputLength { get; }

    public int MaximumObservationLength { get; }

    public string ResponseFormatDescription => PromptTemplates.ResponseFormatV1_0;

    public string Parse(LlmResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return (response.Content ?? string.Empty).Trim('\r', '\n');
    }

    public JazMessage RenderObservation(Continue result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new JazMessage(
            MessageRole.User,
            StringAbbreviator.Abbreviate(result.Output, MaximumObservationLength),
            MessageProvenance.Observation);
    }

    public IReadOnlyList<JazMessage> RenderInitial(ProtocolInitialContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string system = PromptTemplates.RenderSystem(
            ResponseFormatDescription,
            context.ReplDescription,
            context.HistoryDescription,
            context.Subinvoke,
            context.Scope,
            context.ExecutionMode == ReplExecutionMode.Asynchronous);
        string user = PromptTemplates.RenderUser(context.Inputs, context.Subinvoke?.Name, MaximumInputLength);
        return
        [
            new JazMessage(MessageRole.System, system, MessageProvenance.System),
            new JazMessage(MessageRole.User, user, MessageProvenance.Caller)
        ];
    }
}
