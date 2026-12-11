using System.Text.Json.Serialization;

namespace Jaz;

public sealed record JazMessage
{
    public JazMessage(
        MessageRole role,
        string? content,
        MessageProvenance provenance = MessageProvenance.Caller,
        MessageSidecar? sidecar = null)
    {
        Role = role;
        Content = content;
        Provenance = provenance;
        Sidecar = sidecar;
    }

    public MessageRole Role { get; init; }

    public string? Content { get; init; }

    public MessageProvenance Provenance { get; init; }

    public MessageSidecar? Sidecar { get; init; }
}
