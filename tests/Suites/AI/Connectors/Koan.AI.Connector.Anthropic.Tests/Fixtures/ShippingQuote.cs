namespace Koan.AI.Connector.Anthropic.Tests.Fixtures;

/// <summary>The structured-output shape requested through <c>Ai.Chat&lt;T&gt;</c>.</summary>
public sealed record ShippingQuote(string Carrier, int Days);
