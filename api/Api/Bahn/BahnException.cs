using ModelContextProtocol;

namespace Api.Bahn;

/// <summary>
/// Erwarteter Fehler mit einer Meldung für das Modell. Das MCP-SDK gibt nur den Text einer
/// <see cref="McpException"/> weiter; andere Ausnahmen werden zu einer allgemeinen Meldung.
/// </summary>
public sealed class BahnException : McpException
{
    public BahnException(string message)
        : base(message)
    {
    }

    public BahnException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
