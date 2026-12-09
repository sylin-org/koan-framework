using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Json.Tests.Specs;

/// <summary>
/// The JSON store directory one host writes to, read from that host's own configuration. A spec that asserts over the
/// files on disk asks its own host, so classes running side by side never read each other's directory.
/// </summary>
internal static class JsonStoreRoot
{
    public static string Of(IServiceProvider services)
        => services.GetRequiredService<IConfiguration>()["Koan:Data:Json:DirectoryPath"]
           ?? throw new InvalidOperationException("The host names no Koan:Data:Json:DirectoryPath.");

    public static string Of(IReadOnlyDictionary<string, string?> settings)
        => settings["Koan:Data:Json:DirectoryPath"]
           ?? throw new InvalidOperationException("The settings name no Koan:Data:Json:DirectoryPath.");
}
