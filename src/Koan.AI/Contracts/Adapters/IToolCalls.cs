namespace Koan.AI.Contracts.Adapters;

/// <summary>
/// A chat provider whose wire carries tool calls natively (Ai§4, a guarantee). It adds no member: whether a model
/// calls tools is a limit (<see cref="Models.AiModelLimits.CallsTools"/>), which the layer answers.
/// </summary>
public interface IToolCalls : IChat;
