namespace Jaz;

public interface IProtocol
{
    string ResponseFormatDescription { get; }

    string Parse(LlmResponse response);

    JazMessage RenderObservation(Continue result);

    IReadOnlyList<JazMessage> RenderInitial(ProtocolInitialContext context);
}
