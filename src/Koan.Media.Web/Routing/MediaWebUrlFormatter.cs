namespace Koan.Media.Web.Routing;

/// <summary>
/// Formats routed media URLs for <see cref="MediaEntity"/> instances, using <c>/media/{id}</c>
/// when a single entity source is registered and <c>/media/source/{source}/{id}</c> when
/// multiple entity sources coexist.
/// </summary>
internal sealed class MediaWebUrlFormatter : IMediaUrlFormatter
{
    private readonly IMediaSourceResolver _resolver;

    public MediaWebUrlFormatter(IMediaSourceResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    public Uri FormatUrl(Type entityType, string id, string? recipe = null)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var entityRegistrations = _resolver.Registrations
            .Where(static r => r.EntityType is not null)
            .ToArray();

        string basePath;
        if (entityRegistrations.Length > 1)
        {
            var match = entityRegistrations.FirstOrDefault(r => r.EntityType == entityType)
                ?? entityRegistrations.FirstOrDefault(r => string.Equals(r.Name, entityType.Name, StringComparison.OrdinalIgnoreCase));
            var sourceName = match?.Name ?? entityType.Name;
            basePath = $"/media/source/{Uri.EscapeDataString(sourceName)}/{Uri.EscapeDataString(id)}";
        }
        else
        {
            basePath = $"/media/{Uri.EscapeDataString(id)}";
        }

        var path = string.IsNullOrWhiteSpace(recipe)
            ? basePath
            : $"{basePath}/{Uri.EscapeDataString(recipe)}";
        return new Uri(path, UriKind.Relative);
    }
}
