namespace Koan.AI.Connectors.Testing;

/// <summary>How an <see cref="AiWireResponse"/> is written.</summary>
public enum AiWireResponseKind
{
    /// <summary>A status, headers, and a complete body.</summary>
    Body,

    /// <summary>A <c>text/event-stream</c> written event by event with a flush after each.</summary>
    EventStream,

    /// <summary>The connection is aborted without an answer.</summary>
    Abort
}
