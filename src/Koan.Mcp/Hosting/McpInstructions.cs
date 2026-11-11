using Koan.Mcp.Options;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Hosting;

/// <summary>What <c>initialize</c> tells a client, decided once for the handshake and for the console that shows it (AI-0042): the
/// application's <see cref="IMcpInstructions"/>, else <c>Koan:Mcp:Instructions</c>, else the application's description.</summary>
internal static class McpInstructions
{
    public static async Task<string?> Of(IServiceProvider? services, McpServerOptions options, CancellationToken ct)
    {
        if (services?.GetService<IMcpInstructions>() is { } provider) return await provider.Instructions(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(options.Instructions)) return options.Instructions;
        var description = Koan.Core.KoanEnv.CurrentSnapshot.Application.Description;
        return string.IsNullOrWhiteSpace(description) ? null : description;
    }

    /// <summary>The application's own version, as its entry assembly states it: its informational version without the build
    /// metadata after <c>+</c>, else its assembly version; the framework's own version says nothing of the application.</summary>
    public static string Version()
    {
        var entry = System.Reflection.Assembly.GetEntryAssembly();
        var stated = entry?.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(stated)) return stated.Split('+')[0];
        return entry?.GetName().Version?.ToString() ?? "0.0.0";
    }
}
