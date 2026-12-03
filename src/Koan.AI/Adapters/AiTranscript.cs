using System.Text;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Adapters;

/// <summary>
/// A conversation as role-labelled prompt text, for a transport that takes one prompt rather than messages (Ai§5 T8):
/// each turn is a <c>[role]</c> block, a tool result is a <c>[tool:name]</c> block, an earlier tool call reads
/// <c>[called tool name with {arguments}]</c>, and the attachments the transport can read are listed last.
/// </summary>
public static class AiTranscript
{
    /// <summary>Renders <paramref name="messages"/> as labelled blocks, then <paramref name="attachments"/> as an
    /// <c>[attachments]</c> list. A message with no text is left out.</summary>
    /// <param name="messages">The turns, in order. A transport with its own system channel passes the others only.</param>
    /// <param name="attachments">References the transport resolves, spelled as it reads them (for example <c>@file.pdf</c>).</param>
    public static string Render(IEnumerable<AiMessage> messages, IEnumerable<string>? attachments = null)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var prompt = new StringBuilder();
        foreach (var message in messages)
        {
            var text = Text(message);
            if (string.IsNullOrWhiteSpace(text)) continue;

            prompt.Append('[').Append(Label(message)).Append(']').Append('\n').Append(text.Trim()).Append("\n\n");
        }

        var listed = attachments?.Where(static reference => !string.IsNullOrWhiteSpace(reference)).ToArray() ?? [];
        if (listed.Length > 0)
        {
            prompt.Append("[attachments]\n");
            foreach (var reference in listed) prompt.Append("- ").Append(reference).Append('\n');
        }

        return prompt.ToString().Trim();
    }

    /// <summary>The text of the system messages among <paramref name="messages"/>, for a transport with its own
    /// system channel; null when there is none.</summary>
    public static string? System(IEnumerable<AiMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var text = string.Join("\n\n", messages
            .Where(IsSystem)
            .Select(Text)
            .Where(static part => !string.IsNullOrWhiteSpace(part)));
        return text.Length > 0 ? text : null;
    }

    /// <summary>Whether <paramref name="message"/> is a system message.</summary>
    public static bool IsSystem(AiMessage message)
        => string.Equals(message?.Role?.Trim(), "system", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A message's text: its text parts (else its content), each earlier tool call it carries as
    /// <c>[called tool name with {arguments}]</c>, and the text of a tool result part.
    /// </summary>
    public static string Text(AiMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Parts is not { Count: > 0 } parts)
        {
            return message.Content ?? "";
        }

        var lines = new List<string>();
        var texts = parts
            .Where(static part => part.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(part.Text))
            .Select(static part => part.Text!)
            .ToList();
        if (texts.Count > 0) lines.AddRange(texts);
        else if (!string.IsNullOrWhiteSpace(message.Content)) lines.Add(message.Content);

        foreach (var part in parts)
        {
            if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
            {
                var name = part.Data is AiToolCall call ? call.Name : "";
                var arguments = part.Data is AiToolCall withArguments ? withArguments.ArgumentsJson : part.Text;
                lines.Add($"[called tool {name} with {(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments)}]");
            }
            else if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase) &&
                     (part.Text ?? part.Data?.ToString()) is { Length: > 0 } result)
            {
                lines.Add(result);
            }
        }

        return string.Join("\n", lines);
    }

    private static string Label(AiMessage message)
    {
        var role = string.IsNullOrWhiteSpace(message.Role) ? "user" : message.Role.Trim().ToLowerInvariant();
        return role == "tool" ? $"tool:{message.Name ?? message.ToolCallId ?? "result"}" : role;
    }
}
