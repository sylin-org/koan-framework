namespace Koan.AI.Cli;

/// <summary>
/// A materialized attachment file inside a <see cref="CliAttachmentSandbox"/>.
/// </summary>
public sealed record CliSandboxedAttachment(
    string FullPath,
    string FileName,
    string MimeType,
    long SizeBytes);

/// <summary>
/// Creates an isolated per-invocation temporary directory for CLI adapters so subprocesses
/// never execute inside the caller's source repository and always clean up materialized attachments.
/// </summary>
public sealed class CliAttachmentSandbox : IDisposable
{
    private readonly List<CliSandboxedAttachment> _files = [];
    private bool _disposed;

    public CliAttachmentSandbox(IReadOnlyList<AiAttachment>? attachments = null)
    {
        SandboxDirectory = Path.Combine(Path.GetTempPath(), "koan-ai-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(SandboxDirectory);

        if (attachments is { Count: > 0 })
        {
            Materialize(attachments);
        }
    }

    public string SandboxDirectory { get; }

    public IReadOnlyList<CliSandboxedAttachment> Files => _files;

    private void Materialize(IReadOnlyList<AiAttachment> attachments)
    {
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < attachments.Count; i++)
        {
            var attachment = attachments[i];
            if (attachment is null || attachment.Data.Length == 0)
            {
                continue;
            }

            var fileName = SanitizeFileName(attachment.FileName, attachment.MimeType, i + 1, usedNames);
            var fullPath = Path.Combine(SandboxDirectory, fileName);

            File.WriteAllBytes(fullPath, attachment.Data);
            _files.Add(new CliSandboxedAttachment(
                FullPath: fullPath,
                FileName: fileName,
                MimeType: attachment.MimeType,
                SizeBytes: attachment.Data.LongLength));
        }
    }

    private static string SanitizeFileName(
        string? rawName,
        string? mimeType,
        int index,
        HashSet<string> usedNames)
    {
        var baseName = Path.GetFileName(rawName ?? string.Empty).Trim();
        var invalidChars = Path.GetInvalidFileNameChars();
        var chars = new char[baseName.Length];
        for (var i = 0; i < baseName.Length; i++)
        {
            var c = baseName[i];
            chars[i] = Array.IndexOf(invalidChars, c) >= 0 || c == '/' || c == '\\' ? '_' : c;
        }

        var sanitized = new string(chars).Trim().TrimStart('.');
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            sanitized = $"attachment-{index}{AiAttachmentNormalizer.InferExtension(mimeType)}";
        }
        else if (string.IsNullOrWhiteSpace(Path.GetExtension(sanitized)))
        {
            var ext = AiAttachmentNormalizer.InferExtension(mimeType);
            if (!string.Equals(ext, ".bin", StringComparison.OrdinalIgnoreCase))
            {
                sanitized += ext;
            }
        }

        var candidate = sanitized;
        var stem = Path.GetFileNameWithoutExtension(sanitized);
        var extension = Path.GetExtension(sanitized);
        var suffix = 2;

        while (!usedNames.Add(candidate))
        {
            candidate = $"{stem}-{suffix}{extension}";
            suffix++;
        }

        return candidate;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (Directory.Exists(SandboxDirectory))
            {
                Directory.Delete(SandboxDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort recursive cleanup of temp sandbox.
        }
    }
}
