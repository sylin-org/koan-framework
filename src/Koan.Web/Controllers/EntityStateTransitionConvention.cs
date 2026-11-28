using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Core.Lifecycle;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Web.Controllers;

internal sealed record StateTransitionMetadata(Type EntityType, string Verb);

/// <summary>
/// DATA-0178: Auto-projects <c>POST "{id}/{verb}"</c> actions onto every <see cref="EntityWriteController{TEntity}"/>
/// that is neither <see cref="DeclaredAttribute"/> nor <see cref="ExplicitEndpointsAttribute"/> for each distinct
/// transition verb declared on <c>TEntity</c>, skipping any verb already handled by an explicit <c>[HttpPost]</c>
/// action on the controller.
/// </summary>
internal sealed class EntityStateTransitionConvention(IEnumerable<IEntityStateMachineCatalog> stateMachines)
    : IApplicationModelConvention, IConfigureOptions<MvcOptions>
{
    internal const string VerbPropertyKey = "Koan.Web.StateTransitionVerb";

    private readonly IReadOnlyDictionary<Type, IEntityStateMachineCatalog> _catalogs = stateMachines
        .GroupBy(static c => c.EntityType)
        .ToDictionary(static g => g.Key, static g => g.First());

    public void Configure(MvcOptions options) => options.Conventions.Add(this);

    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            var controllerType = controller.ControllerType.AsType();
            if (EntityOperation.IsDeclared(controllerType) || controllerType.IsDefined(typeof(ExplicitEndpointsAttribute), inherit: true))
            {
                continue;
            }

            var entityType = FindWriteEntityType(controllerType);
            if (entityType is null || !_catalogs.TryGetValue(entityType, out var catalog))
            {
                continue;
            }

            var verbs = catalog.StateMachines
                .SelectMany(static m => m.Transitions)
                .Select(static t => t.Verb)
                .Where(static v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (verbs.Length == 0)
            {
                continue;
            }

            var executeMethod = controllerType.GetMethod(
                nameof(EntityWriteController<IEntity>.ExecuteStateTransition),
                BindingFlags.Public | BindingFlags.Instance);
            if (executeMethod is null)
            {
                continue;
            }

            var explicitPostTemplates = CollectExplicitPostTemplates(controller);
            var actionAttributes = executeMethod.GetCustomAttributes(inherit: true)
                .Where(static a => a is not NonActionAttribute)
                .ToArray();

            foreach (var verb in verbs)
            {
                var expectedTemplate = $"{{id}}/{verb}";
                if (explicitPostTemplates.Contains(expectedTemplate))
                {
                    continue;
                }

                var action = new ActionModel(executeMethod, actionAttributes)
                {
                    Controller = controller,
                    ActionName = $"Transition_{verb}"
                };
                action.ApiExplorer.IsVisible = controller.ApiExplorer.IsVisible ?? true;
                action.Properties[VerbPropertyKey] = verb;

                foreach (var param in executeMethod.GetParameters())
                {
                    var paramAttrs = param.GetCustomAttributes(inherit: true);
                    action.Parameters.Add(new ParameterModel(param, paramAttrs)
                    {
                        Action = action,
                        ParameterName = param.Name!,
                        BindingInfo = BindingInfo.GetBindingInfo(paramAttrs)
                    });
                }

                var selector = new SelectorModel
                {
                    AttributeRouteModel = new AttributeRouteModel
                    {
                        Template = expectedTemplate
                    }
                };
                selector.ActionConstraints.Add(new HttpMethodActionConstraint([HttpMethods.Post]));
                selector.EndpointMetadata.Add(new HttpMethodMetadata([HttpMethods.Post]));
                selector.EndpointMetadata.Add(new StateTransitionMetadata(entityType, verb));
                action.Selectors.Add(selector);
                action.Filters.Add(StateTransitionGateFilter.Instance);

                controller.Actions.Add(action);
            }
        }
    }

    private static HashSet<string> CollectExplicitPostTemplates(ControllerModel controller)
    {
        var templates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in controller.Actions)
        {
            foreach (var selector in action.Selectors)
            {
                var isPost = selector.ActionConstraints.OfType<HttpMethodActionConstraint>()
                    .Any(static c => c.HttpMethods.Contains(HttpMethods.Post, StringComparer.OrdinalIgnoreCase));
                if (!isPost) continue;

                var template = NormalizeTemplate(selector.AttributeRouteModel?.Template);
                if (!string.IsNullOrEmpty(template))
                {
                    templates.Add(template);
                }
            }
        }
        return templates;
    }

    private static string? NormalizeTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;
        return template.Trim('/');
    }

    private static Type? FindWriteEntityType(Type controllerType)
    {
        for (var type = controllerType; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EntityWriteController<>))
            {
                return type.GetGenericArguments()[0];
            }
        }
        return null;
    }
}

/// <summary>
/// Pre-binding authorization filter for auto-projected state transition actions: enforces authentication rejection,
/// entity-level <c>Write</c> gate, controller-level gates, and coarse transition <c>access:</c> gates before body binding.
/// </summary>
internal sealed class StateTransitionGateFilter : IAsyncAuthorizationFilter
{
    public static readonly StateTransitionGateFilter Instance = new();

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Failure is not null)
        {
            context.Result = Answers.Denied(http, AuthorizeDecision.Challenged());
            return;
        }

        var metadata = http.GetEndpoint()?.Metadata.GetMetadata<StateTransitionMetadata>();
        if (metadata is null)
        {
            return;
        }

        var origins = http.RequestServices.GetService<IOptions<OriginOptions>>()?.Value ?? OriginOptions.Empty;
        var user = OriginStamp.Apply(http.User, OriginResolver.FromHttpContext(http, origins));
        var authorize = http.RequestServices.GetService<IAuthorize>();

        if (await EntityAuthorization.Decide(authorize, user, EntityAuthorizeActions.Write, metadata.EntityType, http.RequestAborted).ConfigureAwait(false) is { } entityDenied)
        {
            context.Result = Answers.Denied(http, entityDenied);
            return;
        }

        if (context.ActionDescriptor is ControllerActionDescriptor descriptor)
        {
            var controllerType = descriptor.ControllerTypeInfo.AsType();
            if (RouteAccess.Gates(controllerType))
            {
                var decision = await EntityAuthorization.Decision(
                    authorize,
                    user,
                    EntityAuthorizeActions.Write,
                    descriptor.MethodInfo,
                    http.Request.RouteValues,
                    http.RequestAborted).ConfigureAwait(false);
                if (decision is not AuthorizeDecision.Allow)
                {
                    context.Result = Answers.Denied(http, decision);
                    return;
                }
            }
        }

        var catalogs = http.RequestServices.GetServices<IEntityStateMachineCatalog>();
        var matching = catalogs
            .Where(c => c.EntityType == metadata.EntityType)
            .SelectMany(c => c.StateMachines)
            .SelectMany(m => m.Transitions.Where(t => string.Equals(t.Verb, metadata.Verb, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (matching.Count > 0 && matching.All(t => !string.IsNullOrWhiteSpace(t.Access)))
        {
            var grants = http.RequestServices.GetService<IAgentGrantStore>();
            AuthorizeDecision? lastDenied = null;
            foreach (var accessExpr in matching.Select(t => t.Access!).Distinct(StringComparer.Ordinal))
            {
                var actionGate = AccessGateParser.ParseValue(accessExpr, metadata.EntityType.Name, metadata.Verb);
                var decision = await EntityFloorAuthorizationProvider.EvaluateGate(
                    actionGate, metadata.EntityType, user, grants, http.RequestAborted).ConfigureAwait(false);
                if (decision is AuthorizeDecision.Allow)
                {
                    return;
                }
                lastDenied = decision;
            }

            if (lastDenied is not null)
            {
                context.Result = Answers.Denied(http, lastDenied);
            }
        }
    }
}
