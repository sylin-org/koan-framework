namespace Koan.AI.Contracts.Adapters;

/// <summary>
/// A chat provider whose wire constrains an answer to a JSON schema natively (Ai§4, a guarantee). It adds no member:
/// whether a model constrains is a limit (<see cref="Models.AiModelLimits.Constrains"/>), which the layer answers.
/// </summary>
public interface INativeSchema : IChat;
