namespace AotRelational;

/// <summary>Where an <see cref="AotProject"/> stands. Serialized by name on the wire and in the document.</summary>
public enum AotStage
{
    Draft = 0,
    Active = 1,
    Closed = 2
}
