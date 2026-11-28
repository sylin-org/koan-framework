using System.Reflection;
using Koan.Core.Hosting.Bootstrap;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.Media.Web.Routing;

/// <summary>Compiles media source registrations from the application's concrete <see cref="MediaEntity"/> types.</summary>
internal static class MediaSourceDiscovery
{
    internal sealed record Selection(int CandidateCount, string Summary, bool SourceRegistered);

    public static Selection RegisterDefault(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var candidates = SafeGetTypes(AssemblyCache.Instance.GetAllAssemblies())
            .Where(IsConcreteMediaEntity)
            .Distinct()
            .OrderBy(static type => type.FullName, StringComparer.Ordinal)
            .ToArray();

        return RegisterDefault(services, candidates);
    }

    internal static Selection RegisterDefault(IServiceCollection services, IReadOnlyList<Type> candidates)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(candidates);

        services.TryAddSingleton<MediaRefSource>();
        services.TryAddSingleton<IMediaSourceResolver, MediaSourceResolver>();
        services.TryAddSingleton<IMediaUrlFormatter, MediaWebUrlFormatter>();

        var hasExplicitMediaSource = services.Any(static d =>
            d.ServiceType == typeof(IMediaSource)
            && d.ImplementationType != typeof(CompositeMediaSource));

        var hasExplicitRegistrations = services.Any(static d => d.ServiceType == typeof(MediaSourceRegistration));

        if (hasExplicitMediaSource && !hasExplicitRegistrations)
        {
            return new Selection(
                candidates.Count,
                $"Explicit IMediaSource; {candidates.Count} concrete MediaEntity candidate(s) discovered.",
                true);
        }

        // Accumulate registrations for every concrete MediaEntity not yet explicitly registered.
        foreach (var candidate in candidates)
        {
            if (!IsConcreteMediaEntity(candidate)) continue;

            var alreadyRegistered = services.Any(d =>
                d.ServiceType == typeof(MediaSourceRegistration)
                && d.ImplementationInstance is MediaSourceRegistration reg
                && reg.EntityType == candidate);

            if (alreadyRegistered) continue;

            var sourceType = typeof(MediaEntitySource<>).MakeGenericType(candidate);
            services.TryAddSingleton(sourceType);
            services.AddSingleton(new MediaSourceRegistration(
                candidate.Name,
                candidate,
                sp => (IMediaSource)sp.GetRequiredService(sourceType),
                isExplicit: false));
        }

        var registrations = services
            .Where(static d => d.ServiceType == typeof(MediaSourceRegistration))
            .Select(static d => d.ImplementationInstance)
            .OfType<MediaSourceRegistration>()
            .ToArray();

        if (registrations.Length == 0)
        {
            return new Selection(
                0,
                "Inert: no concrete MediaEntity discovered, so Media Web exposes no default IMediaSource. " +
                "Define a MediaEntity, use MediaRef (/media/ref/{key}), or register an IMediaSource.",
                false);
        }

        if (registrations.Length == 1 && !hasExplicitRegistrations && !hasExplicitMediaSource)
        {
            var single = registrations[0];
            var singleSourceType = typeof(MediaEntitySource<>).MakeGenericType(single.EntityType!);
            services.TryAddSingleton(singleSourceType);
            services.TryAddSingleton<IMediaSource>(sp => (IMediaSource)sp.GetRequiredService(singleSourceType));
            return new Selection(
                candidates.Count,
                $"Automatic Entity source: {single.EntityType!.FullName}.",
                true);
        }

        MediaSourceServiceCollectionExtensions.EnsureMultiSourceInfrastructure(services);
        var names = string.Join(", ", registrations.Select(static r => r.Name));
        return new Selection(
            candidates.Count,
            $"Multi-source Media routing active ({registrations.Length} source(s): {names}).",
            true);
    }

    private static bool IsConcreteMediaEntity(Type type)
        => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }
           && typeof(MediaEntity).IsAssignableFrom(type);

    private static IEnumerable<Type> SafeGetTypes(IEnumerable<Assembly> assemblies)
    {
        foreach (var assembly in assemblies)
        {
            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                types = exception.Types;
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
            {
                if (type is not null) yield return type;
            }
        }
    }
}
