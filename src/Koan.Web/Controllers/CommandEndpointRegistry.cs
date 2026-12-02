using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Core.Hosting.Bootstrap;
using Koan.Data.Core.Commands;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace Koan.Web.Controllers;

/// <summary>
/// Discovery and MVC registration for auto-projected <see cref="CommandAttribute"/> endpoints (DATA-0177).
/// </summary>
internal static class CommandEndpointRegistry
{
    public static Type? CommandTypeOf(Type? controller)
        => controller is { IsGenericType: true } && controller.GetGenericTypeDefinition() == typeof(CommandEndpointController<,>)
            ? controller.GetGenericArguments()[0]
            : null;

    public static Type? ResultTypeOf(Type? controller)
        => controller is { IsGenericType: true } && controller.GetGenericTypeDefinition() == typeof(CommandEndpointController<,>)
            ? controller.GetGenericArguments()[1]
            : null;

    public static bool IsCommandController(Type? controller) => CommandTypeOf(controller) is not null;

    public static Type ResolveResultType(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);

        var interfaces = commandType.GetInterfaces()
            .Where(static i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICommand<>))
            .ToArray();

        if (interfaces.Length == 0)
        {
            throw new InvalidOperationException(
                $"[Command] type '{commandType.FullName}' must implement Koan.Data.Core.Commands.ICommand<TResult>.");
        }

        if (interfaces.Length > 1)
        {
            throw new InvalidOperationException(
                $"[Command] type '{commandType.FullName}' implements multiple ICommand<TResult> interfaces, which is ambiguous for auto-projection.");
        }

        return interfaces[0].GetGenericArguments()[0];
    }

    internal static Type CreateControllerType(Type commandType, Type resultType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        ArgumentNullException.ThrowIfNull(resultType);

        if (resultType.IsValueType && !RuntimeFeature.IsDynamicCodeSupported)
        {
            throw new NotSupportedException(
                $"[Command] '{commandType.FullName}' returns value type '{resultType.Name}', which cannot project " +
                $"CommandEndpointController<{commandType.Name}, {resultType.Name}> without dynamic code (NativeAOT). " +
                "Return a reference-type result class or record instead.");
        }

        return typeof(CommandEndpointController<,>).MakeGenericType(commandType, resultType);
    }

    public static IReadOnlyList<(Type CommandType, Type ResultType, CommandAttribute Attribute)> Discover(IEnumerable<Assembly> assemblies)
    {
        var results = new List<(Type CommandType, Type ResultType, CommandAttribute Attribute)>();
        var seen = new HashSet<Type>();

        foreach (var assembly in assemblies)
        {
            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
            {
                if (type is null || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }

                var attr = type.GetCustomAttribute<CommandAttribute>(inherit: false);
                if (attr is null || !seen.Add(type))
                {
                    continue;
                }

                var resultType = ResolveResultType(type);
                results.Add((type, resultType, attr));
            }
        }

        return results;
    }
}

/// <summary>
/// Registers closed <see cref="CommandEndpointController{TCommand, TResult}"/> controllers for every discovered <c>[Command]</c>.
/// </summary>
internal sealed class CommandEndpointFeatureProvider : IApplicationFeatureProvider<ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
    {
        var assemblies = new HashSet<Assembly>(AssemblyCache.Instance.GetAllAssemblies());
        foreach (var part in parts.OfType<AssemblyPart>())
        {
            assemblies.Add(part.Assembly);
        }

        foreach (var (commandType, resultType, _) in CommandEndpointRegistry.Discover(assemblies))
        {
            var controllerType = CommandEndpointRegistry
                .CreateControllerType(commandType, resultType)
                .GetTypeInfo();

            if (!feature.Controllers.Contains(controllerType))
            {
                feature.Controllers.Add(controllerType);
            }
        }
    }
}

/// <summary>
/// Configures route templates, HTTP method constraints, metadata, and authorization filters for <see cref="CommandEndpointController{TCommand, TResult}"/>.
/// </summary>
internal sealed class CommandEndpointConvention : IApplicationModelConvention, IConfigureOptions<MvcOptions>
{
    public void Configure(MvcOptions options) => options.Conventions.Add(this);

    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            Apply(controller);
        }
    }

    private static void Apply(ControllerModel controller)
    {
        if (CommandEndpointRegistry.CommandTypeOf(controller.ControllerType.AsType()) is not { } commandType)
        {
            return;
        }

        var attr = commandType.GetCustomAttribute<CommandAttribute>(inherit: false);
        if (attr is null)
        {
            return;
        }

        var apiExplorerSettings = commandType.GetCustomAttribute<ApiExplorerSettingsAttribute>(inherit: true);
        var isApiVisible = apiExplorerSettings is null || !apiExplorerSettings.IgnoreApi;
        controller.ControllerName = commandType.Name;
        controller.ApiExplorer.IsVisible = isApiVisible;
        controller.ApiExplorer.GroupName ??= apiExplorerSettings?.GroupName;
        controller.Selectors.Clear();

        var executeAction = controller.Actions.FirstOrDefault(static a =>
            string.Equals(a.ActionMethod.Name, nameof(CommandEndpointController<ICommand<object>, object>.Execute), StringComparison.Ordinal));
        if (executeAction is null)
        {
            return;
        }

        executeAction.ActionName = "Execute";
        executeAction.ApiExplorer.IsVisible = isApiVisible;
        executeAction.Selectors.Clear();

        var selector = new SelectorModel
        {
            AttributeRouteModel = new AttributeRouteModel
            {
                Template = attr.Route
            }
        };
        selector.ActionConstraints.Add(new HttpMethodActionConstraint([attr.HttpMethod]));

        var commandAttributes = commandType.GetCustomAttributes(inherit: true);
        foreach (var metadata in commandAttributes)
        {
            selector.EndpointMetadata.Add(metadata);
        }
        executeAction.Selectors.Add(selector);

        if (commandAttributes.OfType<IAllowAnonymous>().Any())
        {
            executeAction.Filters.Add(new AllowAnonymousFilter());
        }
        else if (commandAttributes.OfType<IAuthorizeData>().ToArray() is { Length: > 0 } authorizeData)
        {
            executeAction.Filters.Add(new AuthorizeFilter(authorizeData));
        }

        foreach (var filter in commandAttributes.OfType<IFilterMetadata>())
        {
            if (filter is not IAllowAnonymous && !executeAction.Filters.Contains(filter))
            {
                executeAction.Filters.Add(filter);
            }
        }

        var isMcpProjected = commandType.IsDefined(typeof(ToolAttribute), inherit: false)
            || commandAttributes.Any(static a => a.GetType().FullName is
                "Koan.Mcp.McpAttribute" or "Koan.Mcp.McpEntityAttribute" or "Koan.Mcp.McpToolAttribute");

        if (isMcpProjected || RouteAccess.Judged(executeAction.ActionMethod, controller.ControllerType.AsType()))
        {
            GateFilter.Convention.On(executeAction);
        }
    }
}
