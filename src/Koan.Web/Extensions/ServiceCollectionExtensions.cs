using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using Koan.Core;
using Koan.Core.Json;
using Koan.Core.Modules;
using Koan.Data.Core.Polymorphism;
using Koan.Web.Endpoints;
using Koan.Web.Infrastructure;
using Koan.Web.Options;

namespace Koan.Web.Extensions;

public static class ServiceCollectionExtensions
{
    // Marker to ensure AddKoanWeb runs once
    private sealed class KoanWebMarker { }

    public static IServiceCollection AddKoanWeb(this IServiceCollection services)
    {
        // Idempotence: if we've already wired Koan.Web, no-op
        if (services.Any(d => d.ServiceType == typeof(KoanWebMarker))) return services;
        services.TryAddSingleton<KoanWebMarker>();

        services.AddKoanOptions<KoanWebOptions>(ConfigurationConstants.Web.Section);
        services.AddOptions<EntityEndpointOptions>();
        services.TryAddScoped<EntityRequestContextBuilder>();

        // Core web bits expected by Koan Web apps
        services.AddRouting();
        services.AddControllers(o =>
        {
            o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            o.Filters.Add(new TypeFilterAttribute(typeof(Koan.Web.Transformers.EntityOutputTransformFilter)));
            o.Filters.Add(new TypeFilterAttribute(typeof(Serialization.FieldAccessResultFilter)) { Order = int.MaxValue });
            o.Filters.Add(Filters.ChallengeFilter.Instance);
            o.ModelBinderProviders.Insert(o.ModelBinderProviders.ToList().FindIndex(static provider => provider is Microsoft.AspNetCore.Mvc.ModelBinding.Binders.ArrayModelBinderProvider),
                new Filters.SentEmptyCollectionBinderProvider());
        })
        .AddJsonOptions(j =>
        {
            var wire = KoanJson.CreateWireOptions();
            j.JsonSerializerOptions.PropertyNamingPolicy = wire.PropertyNamingPolicy;
            j.JsonSerializerOptions.DictionaryKeyPolicy = wire.DictionaryKeyPolicy;
            j.JsonSerializerOptions.PropertyNameCaseInsensitive = wire.PropertyNameCaseInsensitive;
            j.JsonSerializerOptions.DefaultIgnoreCondition = wire.DefaultIgnoreCondition;
            j.JsonSerializerOptions.ReferenceHandler = wire.ReferenceHandler;
            j.JsonSerializerOptions.AllowOutOfOrderMetadataProperties = wire.AllowOutOfOrderMetadataProperties;
            j.JsonSerializerOptions.PreferredObjectCreationHandling = wire.PreferredObjectCreationHandling;

            foreach (var converter in wire.Converters)
            {
                if (!j.JsonSerializerOptions.Converters.Any(c => c.GetType() == converter.GetType()))
                    j.JsonSerializerOptions.Converters.Add(converter);
            }
            if (!j.JsonSerializerOptions.Converters.Any(static c => c is EntityPolymorphicConverterFactory))
                j.JsonSerializerOptions.Converters.Add(EntityPolymorphicConverterFactory.Instance);

            if (j.JsonSerializerOptions.TypeInfoResolver is null)
            {
                if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
                {
                    var resolver = new DefaultJsonTypeInfoResolver();
                    resolver.Modifiers.Add(KoanJsonModifiers.ApplyBase);
                    j.JsonSerializerOptions.TypeInfoResolver = resolver;
                }
                else
                {
                    j.JsonSerializerOptions.TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(
                        Serialization.KoanWebJsonContext.Default,
                        new DefaultJsonTypeInfoResolver()).WithAddedModifier(KoanJsonModifiers.ApplyBase);
                }
            }
            else if (j.JsonSerializerOptions.TypeInfoResolver is DefaultJsonTypeInfoResolver standard
                     && standard.GetType() == typeof(DefaultJsonTypeInfoResolver))
            {
                if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
                {
                    standard.Modifiers.Add(KoanJsonModifiers.ApplyBase);
                }
                else
                {
                    j.JsonSerializerOptions.TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(
                        Serialization.KoanWebJsonContext.Default,
                        standard).WithAddedModifier(KoanJsonModifiers.ApplyBase);
                }
            }
            else
            {
                var current = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported
                    ? j.JsonSerializerOptions.TypeInfoResolver
                    : System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(
                        Serialization.KoanWebJsonContext.Default,
                        j.JsonSerializerOptions.TypeInfoResolver);
                j.JsonSerializerOptions.TypeInfoResolver = current.WithAddedModifier(KoanJsonModifiers.ApplyBase);
            }
        });

        // ARCH-0142: a principal a web context placed survives WebApplication's own authentication around what an application adds in Program.
        services.AddAuthentication();
        if (services.Last(static descriptor => descriptor.ServiceType == typeof(IAuthenticationService)) is { ImplementationType: { } authentication } registered)
        {
            services.Remove(registered);
            services.AddScoped<IAuthenticationService>(provider => new Context.PlacedAuthentication((IAuthenticationService)ActivatorUtilities.CreateInstance(provider, authentication)));
        }

        // A host with no authentication scheme answers an unmet authorization requirement 401/403 itself instead of throwing a 500.
        // An application's own handler stands: only ASP.NET's standard registration (or none) is replaced.
        var handler = services.LastOrDefault(static descriptor => descriptor.ServiceType == typeof(Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler));
        if (handler is null
            || handler.ImplementationType == typeof(Microsoft.AspNetCore.Authorization.Policy.AuthorizationMiddlewareResultHandler))
        {
            if (handler is not null) services.Remove(handler);
            services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, Authorization.UnauthenticatedHostResultHandler>();
        }

        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, OptionalTransformerInputFormatterConfigurator>());
        // ARCH-0146: every routed action that declares access is judged before binding, and the host can refuse one that declares nothing.
        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, Filters.GateFilter.Convention>());
        // WEB-0087: a controller that is a hook of its own requests answers none through its hook methods.
        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, Controllers.EntityHooksAreNotActions>());
        // WEB-0091: wherever an action answers GET it answers HEAD.
        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, Controllers.GetAnswersHead>());
        // DATA-0178: project POST "{id}/{verb}" state transition actions on EntityWriteController<T> subclasses.
        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, Controllers.EntityStateTransitionConvention>());
        // DATA-0183: refuse inherited writes and projected transitions on read-only Entities with 405 before binding.
        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, Filters.ReadOnlyStorageFilter.Registration>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, Authorization.RouteAccessStartCheck>());
        services.TryAddEnumerable(ServiceDescriptor.Transient<IPostConfigureOptions<MvcOptions>, Serialization.FieldAccessMvcOptions>());
        WrapValidateNeverObjectValidator(services);
        services.AddKoanOptions<WebPipelineOptions>(ConfigurationConstants.Web.Section + ":Pipeline");
        services.TryAddSingleton<IEntityEndpointDescriptorProvider, DefaultEntityEndpointDescriptorProvider>();
        services.TryAddSingleton<Client.KoanClientSurfaceBuilder>();
        services.TryAddScoped(typeof(IEntityHookPipeline<>), typeof(DefaultEntityHookPipeline<>));
        services.TryAddScoped(typeof(IEntityEndpointService<>), typeof(EntityEndpointService<>));

        return services;
    }

    /// <summary>
    /// WEB-0094: registers a typed <see cref="Client.KoanEntityClient{TEntity}"/> backed by <see cref="IHttpClientFactory"/>.
    /// </summary>
    public static IServiceCollection AddKoanEntityClient<TEntity>(
        this IServiceCollection services,
        string? route = null,
        Action<HttpClient>? configure = null)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(services);
        var clientName = typeof(Client.KoanEntityClient<TEntity>).FullName ?? typeof(Client.KoanEntityClient<TEntity>).Name;
        var builder = services.AddHttpClient(clientName, client => configure?.Invoke(client));
        builder.AddTypedClient((httpClient, _) => new Client.KoanEntityClient<TEntity>(httpClient, route));
        return services;
    }

    public static IServiceCollection AddKoanWeb(this IServiceCollection services, Action<KoanWebOptions> configure)
    {
        services.AddKoanWeb();
        services.Configure(configure);
        return services;
    }

    public static IServiceCollection AsWebApi(this IServiceCollection services)
    {
        services.AddKoanWeb();
        services.AddProblemDetails();
        services.Configure<KoanWebOptions>(o =>
        {
            o.EnableSecureHeaders = true;
            o.EnableStaticFiles = true;
            o.AutoMapControllers = true;
            o.HealthPath = KoanWebConstants.Routes.ApiHealth;
        });
        services.Configure<WebPipelineOptions>(p =>
        {
            p.UseExceptionHandler = true;
            p.UseRateLimiter = false;
        });
        return services;
    }

    public static IServiceCollection WithExceptionHandler(this IServiceCollection services)
    {
        services.Configure<WebPipelineOptions>(p => p.UseExceptionHandler = true);
        return services;
    }

    public static IServiceCollection WithRateLimit(this IServiceCollection services)
    {
        services.Configure<WebPipelineOptions>(p => p.UseRateLimiter = true);
        return services;
    }

    private static void WrapValidateNeverObjectValidator(IServiceCollection services)
    {
        var existing = services.LastOrDefault(static d => d.ServiceType == typeof(Microsoft.AspNetCore.Mvc.ModelBinding.Validation.IObjectModelValidator));
        if (existing is null) return;
        services.Remove(existing);
        services.Add(ServiceDescriptor.Describe(
            typeof(Microsoft.AspNetCore.Mvc.ModelBinding.Validation.IObjectModelValidator),
            provider =>
            {
                var inner = existing.ImplementationInstance as Microsoft.AspNetCore.Mvc.ModelBinding.Validation.IObjectModelValidator
                    ?? (existing.ImplementationFactory is not null
                        ? (Microsoft.AspNetCore.Mvc.ModelBinding.Validation.IObjectModelValidator)existing.ImplementationFactory(provider)
                        : (Microsoft.AspNetCore.Mvc.ModelBinding.Validation.IObjectModelValidator)ActivatorUtilities.CreateInstance(provider, existing.ImplementationType!));
                return new ValidateNeverParameterAwareObjectModelValidator(inner);
            },
            existing.Lifetime));
    }

    private sealed class ValidateNeverParameterAwareObjectModelValidator(
        Microsoft.AspNetCore.Mvc.ModelBinding.Validation.IObjectModelValidator inner)
        : Microsoft.AspNetCore.Mvc.ModelBinding.Validation.IObjectModelValidator
    {
        public void Validate(
            ActionContext actionContext,
            Microsoft.AspNetCore.Mvc.ModelBinding.Validation.ValidationStateDictionary? validationState,
            string prefix,
            object? model)
        {
            if (ShouldSkipValidation(actionContext, prefix))
                return;
            inner.Validate(actionContext, validationState, prefix, model);
        }

        private static bool ShouldSkipValidation(ActionContext actionContext, string prefix)
        {
            var parameters = actionContext.ActionDescriptor?.Parameters;
            if (parameters is null || parameters.Count == 0)
                return false;

            for (var i = 0; i < parameters.Count; i++)
            {
                if (parameters[i] is not Microsoft.AspNetCore.Mvc.Controllers.ControllerParameterDescriptor descriptor)
                    continue;

                var isBody = string.IsNullOrEmpty(prefix)
                    && descriptor.BindingInfo?.BindingSource == Microsoft.AspNetCore.Mvc.ModelBinding.BindingSource.Body;
                var matchesPrefix = !string.IsNullOrEmpty(prefix)
                    && string.Equals(descriptor.BindingInfo?.BinderModelName ?? descriptor.Name, prefix, StringComparison.OrdinalIgnoreCase);

                if ((isBody || matchesPrefix)
                    && descriptor.ParameterInfo.IsDefined(typeof(Microsoft.AspNetCore.Mvc.ModelBinding.Validation.ValidateNeverAttribute), inherit: true))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static IServiceCollection AsProxiedApi(this IServiceCollection services)
    {
        services.Configure<KoanWebOptions>(o => o.IsProxiedApi = true);
        return services;
    }

    public static IServiceCollection SuppressSecurityHeaders(this IServiceCollection services)
        => services.AsProxiedApi();

    /// <summary>
    /// Ensures the specified assembly is registered with MVC's ApplicationPartManager for controller discovery.
    /// This is required for Koan modules with controllers to enable automatic endpoint registration.
    /// Safe to call multiple times (idempotent).
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="assembly">Assembly containing controllers to register</param>
    /// <returns>IMvcBuilder for chaining</returns>
    public static IMvcBuilder AddKoanControllersFrom(this IServiceCollection services, Assembly assembly)
    {
        var mvc = services.AddControllers();
        if (!mvc.PartManager.ApplicationParts.OfType<AssemblyPart>().Any(p => p.Assembly == assembly))
        {
            mvc.PartManager.ApplicationParts.Add(new AssemblyPart(assembly));
        }
        return mvc;
    }

    /// <summary>
    /// Ensures the assembly containing the specified type is registered with MVC's ApplicationPartManager.
    /// Convenience overload for type-safe assembly registration.
    /// </summary>
    /// <typeparam name="TController">A type from the assembly containing controllers</typeparam>
    /// <param name="services">Service collection</param>
    /// <returns>IMvcBuilder for chaining</returns>
    public static IMvcBuilder AddKoanControllersFrom<TController>(this IServiceCollection services)
        => AddKoanControllersFrom(services, typeof(TController).Assembly);
}
