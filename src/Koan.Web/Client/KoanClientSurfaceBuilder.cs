using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Koan.Web.Client;

/// <summary>Synthesized ES module and TypeScript declaration bundle for the current MVC surface.</summary>
public sealed record KoanClientSurface(string Script, string Declarations);

/// <summary>
/// WEB-0094: introspects the live ASP.NET Core MVC surface (<see cref="IActionDescriptorCollectionProvider"/>,
/// <see cref="IEntityStateMachineCatalog"/>, <see cref="EntityOperation"/>, <see cref="EntityOperations"/>,
/// <see cref="FieldPolicy"/>, and <see cref="CommandEndpointRegistry"/>) and synthesizes
/// <c>/_koan/client.mjs</c> and <c>/_koan/client.d.ts</c>.
/// </summary>
public sealed class KoanClientSurfaceBuilder(
    IActionDescriptorCollectionProvider actions,
    IEnumerable<IEntityStateMachineCatalog> stateMachines)
{
    private const string EmbeddingAttributeFullName = "Koan.Data.AI.Attributes.EmbeddingAttribute";
    private const string EmbedAttributeFullName = "Koan.Data.AI.Attributes.EmbedAttribute";

    private static readonly HashSet<string> JsReservedWords = new(StringComparer.Ordinal)
    {
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete",
        "do", "else", "enum", "export", "extends", "false", "finally", "for", "function", "if",
        "import", "in", "instanceof", "new", "null", "return", "super", "switch", "this", "throw",
        "true", "try", "typeof", "var", "void", "while", "with", "yield", "let", "static",
        "implements", "interface", "package", "private", "protected", "public", "await"
    };

    private readonly Lock _gate = new();
    private (int Version, string Fingerprint, KoanClientSurface Surface)? _cache;

    public KoanClientSurface Build()
    {
        var collection = actions.ActionDescriptors;
        var version = collection.Version;
        var descriptors = collection.Items.OfType<ControllerActionDescriptor>().ToArray();
        var grouped = descriptors
            .Where(static a => !IsApiIgnored(a))
            .Select(static a => new { Action = a, ControllerType = a.ControllerTypeInfo.AsType(), EntityType = EntityOperation.EntityOf(a.ControllerTypeInfo.AsType()) })
            .Where(static x => x.EntityType is not null)
            .GroupBy(static x => x.ControllerType)
            .ToArray();

        var readOnlyTypes = new HashSet<Type>();
        var readOnlyNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in grouped)
        {
            var entityType = group.First().EntityType!;
            if (EntityStoragePolicies.For(entityType).ReadOnly)
            {
                readOnlyTypes.Add(entityType);
                readOnlyNames.Add(entityType.FullName ?? entityType.Name);
            }
        }
        var fingerprint = string.Join(",", readOnlyNames.OrderBy(static n => n, StringComparer.Ordinal));

        lock (_gate)
        {
            if (_cache is { } cached
                && cached.Version == version
                && string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                return cached.Surface;
            }

            var entities = DiscoverEntities(grouped.Select(static g => (g.Key, g.First().EntityType!, g.Select(static x => x.Action).ToArray())).ToArray(), readOnlyTypes);
            var commands = DiscoverCommands(descriptors);

            var surface = new KoanClientSurface(
                EmitScript(entities, commands),
                EmitDeclarations(entities, commands));

            _cache = (version, fingerprint, surface);
            return surface;
        }
    }

    private IReadOnlyList<EntitySurfaceDescriptor> DiscoverEntities(
        (Type ControllerType, Type EntityType, ControllerActionDescriptor[] Actions)[] grouped,
        IReadOnlySet<Type> readOnlyTypes)
    {
        var catalogs = stateMachines
            .GroupBy(static c => c.EntityType)
            .ToDictionary(static g => g.Key, static g => g.First());

        var raw = new List<(
            Type ControllerType,
            Type EntityType,
            Type? SummaryType,
            string RoutePrefix,
            bool CanList,
            bool CanGet,
            bool CanQuery,
            bool CanWrite,
            bool CanPatch,
            bool CanDelete,
            bool HasSearch,
            bool HasStream,
            string? StreamRoute,
            bool HasVersion,
            bool IsKeyset,
            string[] TransitionVerbs)>();

        foreach (var (controllerType, entityType, controllerActions) in grouped)
        {
            var readOnly = readOnlyTypes.Contains(entityType);
            var summaryType = ResolveSummaryType(controllerType);
            var routePrefix = ResolveControllerRoutePrefix(controllerType, controllerActions);

            var baseMethodNames = controllerActions
                .Select(static a => a.MethodInfo.GetBaseDefinition().Name)
                .ToHashSet(StringComparer.Ordinal);

            var getCollectionAction = controllerActions.FirstOrDefault(static a =>
                string.Equals(a.MethodInfo.GetBaseDefinition().Name, nameof(EntityReadController<IEntity>.GetCollection), StringComparison.Ordinal));

            var canList = baseMethodNames.Contains(nameof(EntityReadController<IEntity>.GetCollection));
            var canGet = baseMethodNames.Contains(nameof(EntityReadController<IEntity>.GetById));
            var canQuery = baseMethodNames.Contains(nameof(EntityReadController<IEntity>.Query));
            var canWrite = !readOnly && (baseMethodNames.Contains(nameof(EntityWriteController<IEntity>.Upsert))
                || baseMethodNames.Contains(nameof(EntityWriteController<IEntity>.Put)));
            var canPatch = !readOnly && baseMethodNames.Contains(nameof(EntityWriteController<IEntity>.Patch));
            var canDelete = !readOnly && baseMethodNames.Contains(nameof(EntityWriteController<IEntity>.Delete));
            var hasSearchAction = baseMethodNames.Contains(nameof(EntityReadController<IEntity>.Search));
            var isKeyset = getCollectionAction is not null
                && EntityOperation.Of(getCollectionAction.MethodInfo, controllerType).Keyset is not null;

            var hasSearch = hasSearchAction && IsEntitySearchable(entityType);

            EntityDescriptor.TryFor(entityType, out var entityShape);
            var streamAttr = entityType.GetCustomAttribute<StreamChangesAttribute>(inherit: true);
            var hasStream = streamAttr is not null || entityShape?.StreamsChanges == true;
            var streamRoute = hasStream
                ? (!string.IsNullOrWhiteSpace(streamAttr?.Route)
                    ? "/" + streamAttr.Route.Trim().TrimStart('/')
                    : (routePrefix == "/" ? "/stream" : $"{routePrefix}/stream"))
                : null;
            var hasVersion = entityShape?.Version is not null;

            var verbSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!readOnly)
            {
                foreach (var action in controllerActions)
                {
                    if (action.Properties.TryGetValue(EntityStateTransitionConvention.VerbPropertyKey, out var propVerb)
                        && propVerb is string v && !string.IsNullOrWhiteSpace(v))
                    {
                        verbSet.Add(v);
                    }

                    if (action.EndpointMetadata?.OfType<StateTransitionMetadata>().FirstOrDefault() is { } meta
                        && !string.IsNullOrWhiteSpace(meta.Verb))
                    {
                        verbSet.Add(meta.Verb);
                    }
                }

                if (canWrite
                    && !EntityOperation.IsDeclared(controllerType)
                    && !controllerType.IsDefined(typeof(ExplicitEndpointsAttribute), inherit: true)
                    && catalogs.TryGetValue(entityType, out var catalog))
                {
                    foreach (var verb in catalog.StateMachines
                        .SelectMany(static m => m.Transitions)
                        .Select(static t => t.Verb)
                        .Where(static v => !string.IsNullOrWhiteSpace(v)))
                    {
                        verbSet.Add(verb);
                    }
                }
            }

            var transitionVerbs = verbSet.OrderBy(static v => v, StringComparer.Ordinal).ToArray();

            raw.Add((
                controllerType,
                entityType,
                summaryType,
                routePrefix,
                canList,
                canGet,
                canQuery,
                canWrite,
                canPatch,
                canDelete,
                hasSearch,
                hasStream,
                streamRoute,
                hasVersion,
                isKeyset,
                transitionVerbs));
        }

        raw.Sort(static (a, b) =>
        {
            var routeCmp = string.Compare(a.RoutePrefix, b.RoutePrefix, StringComparison.Ordinal);
            return routeCmp != 0
                ? routeCmp
                : string.Compare(a.ControllerType.FullName, b.ControllerType.FullName, StringComparison.Ordinal);
        });

        var usedCollectionNames = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<EntitySurfaceDescriptor>(raw.Count);
        foreach (var item in raw)
        {
            var candidate = DeriveCollectionName(item.RoutePrefix, item.ControllerType);
            var unique = EnsureUniqueIdentifier(candidate, usedCollectionNames);
            result.Add(new EntitySurfaceDescriptor(
                unique,
                item.EntityType,
                item.SummaryType,
                item.RoutePrefix,
                item.CanList,
                item.CanGet,
                item.CanQuery,
                item.CanWrite,
                item.CanPatch,
                item.CanDelete,
                item.HasSearch,
                item.HasStream,
                item.StreamRoute,
                item.HasVersion,
                item.IsKeyset,
                item.TransitionVerbs));
        }

        return result;
    }

    private IReadOnlyList<CommandSurfaceDescriptor> DiscoverCommands(ControllerActionDescriptor[] allActions)
    {
        var raw = new List<(
            Type CommandType,
            Type ResultType,
            CommandAttribute Attribute,
            string Route,
            IReadOnlyList<CommandRouteParam> RouteParams)>();

        var seen = new HashSet<Type>();

        foreach (var action in allActions)
        {
            if (IsApiIgnored(action)) continue;

            var controllerType = action.ControllerTypeInfo.AsType();
            if (CommandEndpointRegistry.CommandTypeOf(controllerType) is not { } commandType
                || CommandEndpointRegistry.ResultTypeOf(controllerType) is not { } resultType)
            {
                continue;
            }

            if (commandType.GetCustomAttribute<ApiExplorerSettingsAttribute>(inherit: true)?.IgnoreApi == true)
            {
                continue;
            }

            if (!seen.Add(commandType))
            {
                continue;
            }

            var attr = commandType.GetCustomAttribute<CommandAttribute>(inherit: false);
            if (attr is null)
            {
                continue;
            }

            var route = "/" + attr.Route.Trim().TrimStart('/');
            var routeParams = ExtractCommandRouteParams(commandType, attr.Route);
            raw.Add((commandType, resultType, attr, route, routeParams));
        }

        raw.Sort(static (a, b) =>
        {
            var routeCmp = string.Compare(a.Route, b.Route, StringComparison.Ordinal);
            return routeCmp != 0
                ? routeCmp
                : string.Compare(a.CommandType.FullName, b.CommandType.FullName, StringComparison.Ordinal);
        });

        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CommandSurfaceDescriptor>(raw.Count);
        foreach (var item in raw)
        {
            var baseName = StripGenericArity(item.CommandType.Name);
            if (baseName.EndsWith("Command", StringComparison.Ordinal) && baseName.Length > "Command".Length)
            {
                baseName = baseName[..^"Command".Length];
            }

            var candidate = ToCamelCaseIdentifier(baseName);
            var unique = EnsureUniqueIdentifier(candidate, usedNames);

            result.Add(new CommandSurfaceDescriptor(
                unique,
                item.CommandType,
                item.ResultType,
                item.Attribute.HttpMethod,
                item.Route,
                item.Attribute.SuccessStatusCode,
                item.RouteParams));
        }

        return result;
    }

    private static IReadOnlyList<CommandRouteParam> ExtractCommandRouteParams(Type commandType, string routeTemplate)
    {
        var pattern = RoutePatternFactory.Parse(routeTemplate);
        if (pattern.Parameters.Count == 0)
        {
            return [];
        }

        var props = commandType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static p => p.GetIndexParameters().Length == 0)
            .ToArray();

        var list = new List<CommandRouteParam>(pattern.Parameters.Count);
        foreach (var param in pattern.Parameters)
        {
            var prop = props.FirstOrDefault(p => string.Equals(p.Name, param.Name, StringComparison.OrdinalIgnoreCase));
            var wireName = prop is not null
                ? ResolveWireName(prop)
                : JsonNamingPolicy.CamelCase.ConvertName(param.Name);
            var clrName = prop?.Name ?? param.Name;
            list.Add(new CommandRouteParam(param.Name, wireName, clrName));
        }

        return list;
    }

    private static string ResolveControllerRoutePrefix(Type controllerType, ControllerActionDescriptor[] actions)
    {
        var listAction = actions.FirstOrDefault(static a =>
            string.Equals(a.MethodInfo.GetBaseDefinition().Name, nameof(EntityReadController<IEntity>.GetCollection), StringComparison.Ordinal)
            || string.Equals(a.MethodInfo.GetBaseDefinition().Name, nameof(EntityWriteController<IEntity>.Upsert), StringComparison.Ordinal));
        if (listAction?.AttributeRouteInfo?.Template is { Length: > 0 } listTemplate)
        {
            return NormalizeRoutePrefix(listTemplate);
        }

        foreach (var action in actions)
        {
            var template = action.AttributeRouteInfo?.Template;
            if (string.IsNullOrWhiteSpace(template)) continue;

            var baseName = action.MethodInfo.GetBaseDefinition().Name;
            if (baseName is nameof(EntityReadController<IEntity>.GetById)
                or nameof(EntityWriteController<IEntity>.Put)
                or nameof(EntityWriteController<IEntity>.Patch)
                or nameof(EntityWriteController<IEntity>.Delete))
            {
                var trimmed = StripSuffixIgnoreCase(template.Trim('/'), "/{id}");
                if (string.Equals(trimmed, "{id}", StringComparison.OrdinalIgnoreCase)) trimmed = "";
                return NormalizeRoutePrefix(trimmed);
            }

            if (baseName == nameof(EntityReadController<IEntity>.Query))
            {
                var trimmed = StripSuffixIgnoreCase(template.Trim('/'), "/query");
                return NormalizeRoutePrefix(trimmed);
            }

            if (baseName == nameof(EntityReadController<IEntity>.Search))
            {
                var trimmed = StripSuffixIgnoreCase(template.Trim('/'), "/search");
                return NormalizeRoutePrefix(trimmed);
            }
        }

        var routeAttr = controllerType.GetCustomAttribute<RouteAttribute>(inherit: true)?.Template;
        if (!string.IsNullOrWhiteSpace(routeAttr))
        {
            var controllerName = actions.FirstOrDefault()?.ControllerName
                ?? StripSuffixIgnoreCase(controllerType.Name, "Controller");
            var expanded = routeAttr.Replace("[controller]", controllerName, StringComparison.OrdinalIgnoreCase);
            return NormalizeRoutePrefix(expanded);
        }

        var fallback = StripSuffixIgnoreCase(controllerType.Name, "Controller");
        return NormalizeRoutePrefix($"api/{ToKebabCase(fallback)}");
    }

    private static bool IsApiIgnored(ControllerActionDescriptor action)
    {
        if (action.ControllerTypeInfo.IsDefined(typeof(ApiExplorerSettingsAttribute), inherit: true))
        {
            var attr = action.ControllerTypeInfo.GetCustomAttribute<ApiExplorerSettingsAttribute>(inherit: true);
            if (attr?.IgnoreApi == true) return true;
        }

        if (action.MethodInfo.GetCustomAttribute<ApiExplorerSettingsAttribute>(inherit: true)?.IgnoreApi == true)
        {
            return true;
        }

        return false;
    }

    private static bool IsEntitySearchable(Type entityType)
    {
        if (Koan.Data.Core.Model.EntityDescriptor.TryFor(entityType, out var descriptor) && descriptor.Search is not null)
        {
            return true;
        }

        if (entityType.IsDefined(typeof(SearchableAttribute), inherit: true))
        {
            return true;
        }

        if (entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Any(static p => p.IsDefined(typeof(SearchableAttribute), inherit: true)))
        {
            return true;
        }

        foreach (var attr in entityType.GetCustomAttributes(inherit: true))
        {
            for (var current = attr.GetType(); current is not null && current != typeof(Attribute); current = current.BaseType)
            {
                if (string.Equals(current.FullName, EmbeddingAttributeFullName, StringComparison.Ordinal)
                    || string.Equals(current.FullName, EmbedAttributeFullName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static Type? ResolveSummaryType(Type controllerType)
    {
        for (var current = controllerType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(EntitySummaryController<,>))
            {
                return current.GetGenericArguments()[1];
            }
        }

        return null;
    }

    private static string EmitScript(
        IReadOnlyList<EntitySurfaceDescriptor> entities,
        IReadOnlyList<CommandSurfaceDescriptor> commands)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("// Generated by Koan.Web (WEB-0094) — zero-build live typed client.");
        sb.AppendLine();
        sb.AppendLine("export class KoanApiError extends Error {");
        sb.AppendLine("  constructor(status, problem, fallbackMessage) {");
        sb.AppendLine("    const detail = problem?.detail;");
        sb.AppendLine("    const title = problem?.title;");
        sb.AppendLine("    super(detail || title || fallbackMessage || `Request failed with status ${status}`);");
        sb.AppendLine("    this.name = \"KoanApiError\";");
        sb.AppendLine("    this.status = status;");
        sb.AppendLine("    this.title = title;");
        sb.AppendLine("    this.detail = detail;");
        sb.AppendLine("    this.word = problem?.word;");
        sb.AppendLine("    this.kind = problem?.kind;");
        sb.AppendLine("    this.errors = problem?.errors;");
        sb.AppendLine("    this.problem = problem;");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function attachEtag(value, etag) {");
        sb.AppendLine("  if (etag && value && typeof value === \"object\") {");
        sb.AppendLine("    Object.defineProperty(value, \"$etag\", {");
        sb.AppendLine("      value: etag,");
        sb.AppendLine("      enumerable: false,");
        sb.AppendLine("      configurable: true,");
        sb.AppendLine("      writable: true,");
        sb.AppendLine("    });");
        sb.AppendLine("  }");
        sb.AppendLine("  return value;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function nextIdempotencyKey() {");
        sb.AppendLine("  if (typeof globalThis.crypto?.randomUUID === \"function\") {");
        sb.AppendLine("    return globalThis.crypto.randomUUID();");
        sb.AppendLine("  }");
        sb.AppendLine("  return \"xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx\".replace(/[xy]/g, (c) => {");
        sb.AppendLine("    const r = (Math.random() * 16) | 0;");
        sb.AppendLine("    const v = c === \"x\" ? r : (r & 0x3) | 0x8;");
        sb.AppendLine("    return v.toString(16);");
        sb.AppendLine("  });");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function buildQueryString(params) {");
        sb.AppendLine("  if (!params || typeof params !== \"object\") return \"\";");
        sb.AppendLine("  const sp = new URLSearchParams();");
        sb.AppendLine("  for (const [key, value] of Object.entries(params)) {");
        sb.AppendLine("    if (value === undefined || value === null || key === \"onError\") continue;");
        sb.AppendLine("    if (Array.isArray(value)) {");
        sb.AppendLine("      for (const item of value) {");
        sb.AppendLine("        if (item !== undefined && item !== null) sp.append(key, String(item));");
        sb.AppendLine("      }");
        sb.AppendLine("    } else if (typeof value === \"object\") {");
        sb.AppendLine("      sp.set(key, JSON.stringify(value));");
        sb.AppendLine("    } else {");
        sb.AppendLine("      sp.set(key, String(value));");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("  const qs = sp.toString();");
        sb.AppendLine("  return qs ? `?${qs}` : \"\";");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function buildRoutePath(template, payload, routeParams) {");
        sb.AppendLine("  if (!routeParams || routeParams.length === 0) {");
        sb.AppendLine("    return { path: template, body: payload };");
        sb.AppendLine("  }");
        sb.AppendLine("  let path = template;");
        sb.AppendLine("  const consumed = new Set();");
        sb.AppendLine("  for (const rp of routeParams) {");
        sb.AppendLine("    const raw = payload?.[rp.wireName] ?? payload?.[rp.clrName] ?? payload?.[rp.paramName];");
        sb.AppendLine("    if (raw !== undefined && raw !== null) {");
        sb.AppendLine("      path = path.replace(new RegExp(`\\\\{${rp.paramName}(?::[^}]+)?\\\\}`, \"i\"), encodeURIComponent(String(raw)));");
        sb.AppendLine("      consumed.add(rp.wireName.toLowerCase());");
        sb.AppendLine("      consumed.add(rp.clrName.toLowerCase());");
        sb.AppendLine("      consumed.add(rp.paramName.toLowerCase());");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("  if (!payload || typeof payload !== \"object\") {");
        sb.AppendLine("    return { path, body: payload };");
        sb.AppendLine("  }");
        sb.AppendLine("  const remaining = {};");
        sb.AppendLine("  let hasRemaining = false;");
        sb.AppendLine("  for (const [k, v] of Object.entries(payload)) {");
        sb.AppendLine("    if (!consumed.has(k.toLowerCase())) {");
        sb.AppendLine("      remaining[k] = v;");
        sb.AppendLine("      hasRemaining = true;");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("  return { path, body: hasRemaining ? remaining : undefined };");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export function createKoanClient(options = {}) {");
        sb.AppendLine("  const baseUrl = (options.baseUrl ?? \"\").replace(/\\/+$/, \"\");");
        sb.AppendLine("  const credentials = options.credentials ?? \"same-origin\";");
        sb.AppendLine("  const fetchImpl = options.fetch ?? (typeof globalThis.fetch === \"function\" ? globalThis.fetch.bind(globalThis) : null);");
        sb.AppendLine();
        sb.AppendLine("  async function resolveHeaders(extra) {");
        sb.AppendLine("    const configured = typeof options.headers === \"function\" ? await options.headers() : (options.headers ?? {});");
        sb.AppendLine("    const headers = { ...configured };");
        sb.AppendLine("    if (options.tenant) headers[\"X-Koan-Tenant\"] = options.tenant;");
        sb.AppendLine("    if (extra) Object.assign(headers, extra);");
        sb.AppendLine("    return headers;");
        sb.AppendLine("  }");
        sb.AppendLine();
        sb.AppendLine("  async function request(method, path, { params, body, contentType, headers: extraHeaders, signal, ifMatch } = {}) {");
        sb.AppendLine("    if (!fetchImpl) throw new Error(\"No fetch implementation available.\");");
        sb.AppendLine("    const url = `${baseUrl}${path}${buildQueryString(params)}`;");
        sb.AppendLine("    const headers = await resolveHeaders({ Accept: \"application/json, application/problem+json\", ...(extraHeaders ?? {}) });");
        sb.AppendLine("    if (ifMatch) headers[\"If-Match\"] = ifMatch;");
        sb.AppendLine("    let serializedBody;");
        sb.AppendLine("    if (body !== undefined) {");
        sb.AppendLine("      headers[\"Content-Type\"] = contentType ?? \"application/json\";");
        sb.AppendLine("      serializedBody = typeof body === \"string\" ? body : JSON.stringify(body);");
        sb.AppendLine("    }");
        sb.AppendLine("    const response = await fetchImpl(url, { method, credentials, headers, body: serializedBody, signal });");
        sb.AppendLine("    const text = response.status === 204 ? \"\" : await response.text();");
        sb.AppendLine("    let parsed;");
        sb.AppendLine("    if (text) {");
        sb.AppendLine("      try { parsed = JSON.parse(text); } catch { parsed = undefined; }");
        sb.AppendLine("    }");
        sb.AppendLine("    if (!response.ok) {");
        sb.AppendLine("      const problem = parsed && typeof parsed === \"object\" ? parsed : { status: response.status, title: response.statusText, detail: text || undefined };");
        sb.AppendLine("      throw new KoanApiError(response.status, problem, response.statusText);");
        sb.AppendLine("    }");
        sb.AppendLine("    if (response.status === 204 || parsed === undefined) return undefined;");
        sb.AppendLine("    const etag = response.headers?.get?.(\"ETag\") ?? response.headers?.get?.(\"etag\") ?? undefined;");
        sb.AppendLine("    return attachEtag(parsed, etag);");
        sb.AppendLine("  }");
        sb.AppendLine();
        sb.AppendLine("  function createEntityClient(cfg) {");
        sb.AppendLine("    const api = {};");
        sb.AppendLine("    if (cfg.canList) {");
        sb.AppendLine("      api.list = (params) => request(\"GET\", cfg.route, { params });");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canGet) {");
        sb.AppendLine("      api.get = (id, params) => request(\"GET\", `${cfg.route}/${encodeURIComponent(String(id))}`, { params });");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canQuery) {");
        sb.AppendLine("      api.where = (filter, params) => {");
        sb.AppendLine("        const parsedFilter = typeof filter === \"string\" ? JSON.parse(filter) : filter;");
        sb.AppendLine("        return request(\"POST\", `${cfg.route}/query`, { body: { ...(params ?? {}), filter: parsedFilter } });");
        sb.AppendLine("      };");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.hasSearch) {");
        sb.AppendLine("      api.search = (q, params) => request(\"GET\", `${cfg.route}/search`, { params: { ...(params ?? {}), q } });");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canWrite) {");
        sb.AppendLine("      api.create = (entity, opts) => request(\"POST\", cfg.route, { body: entity, headers: opts?.headers, signal: opts?.signal, params: opts?.params });");
        sb.AppendLine("      api.update = (id, entity, opts) => request(\"PUT\", `${cfg.route}/${encodeURIComponent(String(id))}`, { body: entity, ifMatch: opts?.ifMatch ?? entity?.$etag, headers: opts?.headers, signal: opts?.signal, params: opts?.params });");
        sb.AppendLine("      api.save = (entity, opts) => {");
        sb.AppendLine("        const ifMatch = opts?.ifMatch ?? entity?.$etag;");
        sb.AppendLine("        const id = entity?.id;");
        sb.AppendLine("        if (ifMatch && id !== undefined && id !== null && id !== \"\") {");
        sb.AppendLine("          return api.update(id, entity, { ...opts, ifMatch });");
        sb.AppendLine("        }");
        sb.AppendLine("        return api.create(entity, opts);");
        sb.AppendLine("      };");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canPatch) {");
        sb.AppendLine("      api.patch = (id, delta, opts) => request(\"PATCH\", `${cfg.route}/${encodeURIComponent(String(id))}`, {");
        sb.AppendLine("        body: delta,");
        sb.AppendLine("        contentType: Array.isArray(delta) ? \"application/json-patch+json\" : \"application/json\",");
        sb.AppendLine("        ifMatch: opts?.ifMatch ?? delta?.$etag,");
        sb.AppendLine("        headers: opts?.headers,");
        sb.AppendLine("        signal: opts?.signal,");
        sb.AppendLine("        params: opts?.params,");
        sb.AppendLine("      });");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canDelete) {");
        sb.AppendLine("      api.remove = (idOrEntity, opts) => {");
        sb.AppendLine("        const isObj = idOrEntity && typeof idOrEntity === \"object\";");
        sb.AppendLine("        const id = isObj ? idOrEntity.id : idOrEntity;");
        sb.AppendLine("        const ifMatch = opts?.ifMatch ?? (isObj ? idOrEntity.$etag : undefined);");
        sb.AppendLine("        return request(\"DELETE\", `${cfg.route}/${encodeURIComponent(String(id))}`, { ifMatch, headers: opts?.headers, signal: opts?.signal, params: opts?.params });");
        sb.AppendLine("      };");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canWrite || (cfg.verbs && cfg.verbs.length > 0)) {");
        sb.AppendLine("      api.transition = (id, verb, body, opts) => request(\"POST\", `${cfg.route}/${encodeURIComponent(String(id))}/${encodeURIComponent(String(verb))}`, {");
        sb.AppendLine("        body: body ?? {},");
        sb.AppendLine("        ifMatch: opts?.ifMatch ?? body?.$etag,");
        sb.AppendLine("        headers: opts?.headers,");
        sb.AppendLine("        signal: opts?.signal,");
        sb.AppendLine("        params: opts?.params,");
        sb.AppendLine("      });");
        sb.AppendLine("      if (cfg.verbs && cfg.verbs.length > 0) {");
        sb.AppendLine("        api.transitions = {};");
        sb.AppendLine("        for (const verb of cfg.verbs) {");
        sb.AppendLine("          api.transitions[verb] = (id, body, opts) => api.transition(id, verb, body, opts);");
        sb.AppendLine("        }");
        sb.AppendLine("      }");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canList) {");
        sb.AppendLine("      api.live = (onChange, params) => {");
        sb.AppendLine("        let currentItems = [];");
        sb.AppendLine("        let closed = false;");
        sb.AppendLine("        let source = null;");
        sb.AppendLine("        const normalizeItems = (res) => Array.isArray(res) ? res : (Array.isArray(res?.items) ? res.items : []);");
        sb.AppendLine("        async function refresh() {");
        sb.AppendLine("          const result = await api.list(params);");
        sb.AppendLine("          currentItems = normalizeItems(result);");
        sb.AppendLine("          onChange?.(currentItems, { type: \"snapshot\", items: currentItems });");
        sb.AppendLine("          return currentItems;");
        sb.AppendLine("        }");
        sb.AppendLine("        if (cfg.hasStream && cfg.streamRoute && typeof globalThis.EventSource === \"function\") {");
        sb.AppendLine("          const streamUrl = `${baseUrl}${cfg.streamRoute}${buildQueryString(params)}`;");
        sb.AppendLine("          source = new globalThis.EventSource(streamUrl, { withCredentials: credentials === \"include\" || credentials === \"same-origin\" });");
        sb.AppendLine("          source.addEventListener(\"upserted\", (evt) => {");
        sb.AppendLine("            if (closed) return;");
        sb.AppendLine("            try {");
        sb.AppendLine("              const envelope = JSON.parse(evt.data);");
        sb.AppendLine("              const item = envelope?.data;");
        sb.AppendLine("              const key = item?.id ?? envelope?.key;");
        sb.AppendLine("              if (!item || key === undefined || key === null) return;");
        sb.AppendLine("              const idx = currentItems.findIndex((x) => String(x?.id) === String(key));");
        sb.AppendLine("              if (idx >= 0) currentItems[idx] = item; else currentItems.push(item);");
        sb.AppendLine("              onChange?.(currentItems, { type: \"upserted\", items: currentItems, key: String(key), data: item });");
        sb.AppendLine("            } catch {}");
        sb.AppendLine("          });");
        sb.AppendLine("          source.addEventListener(\"deleted\", (evt) => {");
        sb.AppendLine("            if (closed) return;");
        sb.AppendLine("            try {");
        sb.AppendLine("              const envelope = JSON.parse(evt.data);");
        sb.AppendLine("              const key = envelope?.key ?? envelope?.data?.id;");
        sb.AppendLine("              if (key === undefined || key === null) return;");
        sb.AppendLine("              const idx = currentItems.findIndex((x) => String(x?.id) === String(key));");
        sb.AppendLine("              if (idx >= 0) currentItems.splice(idx, 1);");
        sb.AppendLine("              onChange?.(currentItems, { type: \"deleted\", items: currentItems, key: String(key), data: envelope?.data ?? null });");
        sb.AppendLine("            } catch {}");
        sb.AppendLine("          });");
        sb.AppendLine("        }");
        sb.AppendLine("        refresh().catch((err) => params?.onError?.(err));");
        sb.AppendLine("        return {");
        sb.AppendLine("          close() { closed = true; if (source) { source.close(); source = null; } },");
        sb.AppendLine("          refresh,");
        sb.AppendLine("          get items() { return currentItems; },");
        sb.AppendLine("        };");
        sb.AppendLine("      };");
        sb.AppendLine("    }");
        sb.AppendLine("    if (cfg.canList) {");
        sb.AppendLine("      api.watch = (params) => {");
        sb.AppendLine("        const freezeItems = (list) => Object.freeze(Array.from(list ?? []));");
        sb.AppendLine("        const normalizeWatchItems = (res) => Array.isArray(res) ? res : (Array.isArray(res?.items) ? res.items : []);");
        sb.AppendLine("        const listeners = new Set();");
        sb.AppendLine("        let snapshot = Object.freeze({ items: Object.freeze([]), loading: true, error: null, connected: false });");
        sb.AppendLine("        let source = null;");
        sb.AppendLine("        let active = false;");
        sb.AppendLine("        let closed = false;");
        sb.AppendLine("        let refreshSeq = 0;");
        sb.AppendLine("        let pendingDeltas = null;");
        sb.AppendLine("        const optimisticLogs = new Set();");
        sb.AppendLine("        const publish = (next) => {");
        sb.AppendLine("          snapshot = Object.freeze({ items: snapshot.items, loading: snapshot.loading, error: snapshot.error, connected: snapshot.connected, ...next });");
        sb.AppendLine("          for (const entry of Array.from(listeners)) entry.listener(snapshot);");
        sb.AppendLine("        };");
        sb.AppendLine("        const getSnapshot = () => snapshot;");
        sb.AppendLine("        const applyDelta = (list, delta) => {");
        sb.AppendLine("          const idx = list.findIndex((x) => String(x?.id) === delta.key);");
        sb.AppendLine("          if (delta.type === \"upserted\") {");
        sb.AppendLine("            const next = Array.from(list);");
        sb.AppendLine("            if (idx >= 0) next[idx] = delta.item; else next.push(delta.item);");
        sb.AppendLine("            return next;");
        sb.AppendLine("          }");
        sb.AppendLine("          if (idx < 0) return list;");
        sb.AppendLine("          const next = Array.from(list);");
        sb.AppendLine("          next.splice(idx, 1);");
        sb.AppendLine("          return next;");
        sb.AppendLine("        };");
        sb.AppendLine("        const receiveDelta = (delta) => {");
        sb.AppendLine("          if (pendingDeltas) pendingDeltas.push(delta);");
        sb.AppendLine("          for (const log of optimisticLogs) log.deltas.push(delta);");
        sb.AppendLine("          const next = applyDelta(snapshot.items, delta);");
        sb.AppendLine("          if (next !== snapshot.items) publish({ items: Object.freeze(next) });");
        sb.AppendLine("        };");
        sb.AppendLine("        const refresh = async () => {");
        sb.AppendLine("          if (closed) return snapshot.items;");
        sb.AppendLine("          const seq = ++refreshSeq;");
        // WEB-0095 (v2.1 review): each refresh() buffers only the deltas that arrive after its own GET was issued. A delta an
        // overlapped, superseded refresh buffered is already reflected in this GET, so replaying it could regress a row.
        sb.AppendLine("          pendingDeltas = [];");
        sb.AppendLine("          try {");
        sb.AppendLine("            const result = await api.list(params);");
        sb.AppendLine("            if (closed || seq !== refreshSeq) return snapshot.items;");
        sb.AppendLine("            let items = normalizeWatchItems(result);");
        sb.AppendLine("            for (const delta of pendingDeltas) items = applyDelta(items, delta);");
        sb.AppendLine("            pendingDeltas = null;");
        sb.AppendLine("            for (const active of optimisticLogs) {");
        sb.AppendLine("              active.superseded = true;");
        sb.AppendLine("              items = active.apply(items);");
        sb.AppendLine("            }");
        sb.AppendLine("            publish({ items: freezeItems(items), loading: false, error: null });");
        sb.AppendLine("            return snapshot.items;");
        sb.AppendLine("          } catch (err) {");
        sb.AppendLine("            if (closed || seq !== refreshSeq) return snapshot.items;");
        sb.AppendLine("            pendingDeltas = null;");
        sb.AppendLine("            publish({ loading: false, error: err });");
        sb.AppendLine("            throw err;");
        sb.AppendLine("          }");
        sb.AppendLine("        };");
        sb.AppendLine("        const openStream = () => {");
        sb.AppendLine("          if (!(cfg.hasStream && cfg.streamRoute && typeof globalThis.EventSource === \"function\")) return;");
        sb.AppendLine("          const streamUrl = `${baseUrl}${cfg.streamRoute}${buildQueryString(params)}`;");
        sb.AppendLine("          const stream = new globalThis.EventSource(streamUrl, { withCredentials: credentials === \"include\" || credentials === \"same-origin\" });");
        sb.AppendLine("          let reconnecting = false;");
        sb.AppendLine("          source = stream;");
        sb.AppendLine("          stream.addEventListener(\"open\", () => {");
        sb.AppendLine("            if (source !== stream) return;");
        sb.AppendLine("            if (!snapshot.connected) publish({ connected: true });");
        sb.AppendLine("            if (reconnecting) {");
        sb.AppendLine("              reconnecting = false;");
        sb.AppendLine("              refresh().catch((err) => params?.onError?.(err));");
        sb.AppendLine("            }");
        sb.AppendLine("          });");
        sb.AppendLine("          stream.addEventListener(\"error\", () => {");
        sb.AppendLine("            if (source !== stream) return;");
        sb.AppendLine("            reconnecting = true;");
        sb.AppendLine("            if (snapshot.connected) publish({ connected: false });");
        sb.AppendLine("          });");
        sb.AppendLine("          stream.addEventListener(\"upserted\", (evt) => {");
        sb.AppendLine("            if (source !== stream) return;");
        sb.AppendLine("            try {");
        sb.AppendLine("              const envelope = JSON.parse(evt.data);");
        sb.AppendLine("              const item = envelope?.data;");
        sb.AppendLine("              const key = item?.id ?? envelope?.key;");
        sb.AppendLine("              if (!item || key === undefined || key === null) return;");
        sb.AppendLine("              receiveDelta({ type: \"upserted\", key: String(key), item });");
        sb.AppendLine("            } catch {}");
        sb.AppendLine("          });");
        sb.AppendLine("          stream.addEventListener(\"deleted\", (evt) => {");
        sb.AppendLine("            if (source !== stream) return;");
        sb.AppendLine("            try {");
        sb.AppendLine("              const envelope = JSON.parse(evt.data);");
        sb.AppendLine("              const key = envelope?.key ?? envelope?.data?.id;");
        sb.AppendLine("              if (key === undefined || key === null) return;");
        sb.AppendLine("              receiveDelta({ type: \"deleted\", key: String(key) });");
        sb.AppendLine("            } catch {}");
        sb.AppendLine("          });");
        sb.AppendLine("        };");
        sb.AppendLine("        const activate = () => {");
        sb.AppendLine("          if (closed) return;");
        sb.AppendLine("          active = true;");
        sb.AppendLine("          openStream();");
        sb.AppendLine("          refresh().catch((err) => params?.onError?.(err));");
        sb.AppendLine("        };");
        sb.AppendLine("        const deactivate = () => {");
        sb.AppendLine("          active = false;");
        sb.AppendLine("          refreshSeq += 1;");
        sb.AppendLine("          pendingDeltas = [];");
        sb.AppendLine("          if (source) { source.close(); source = null; }");
        sb.AppendLine("          if (snapshot.connected) publish({ connected: false });");
        sb.AppendLine("        };");
        sb.AppendLine("        const subscribe = (listener) => {");
        sb.AppendLine("          if (closed) {");
        sb.AppendLine("            listener(snapshot);");
        sb.AppendLine("            return () => {};");
        sb.AppendLine("          }");
        sb.AppendLine("          const entry = { listener };");
        sb.AppendLine("          listener(snapshot);");
        sb.AppendLine("          if (closed) return () => {};");
        sb.AppendLine("          listeners.add(entry);");
        sb.AppendLine("          if (!active) activate();");
        sb.AppendLine("          let subscribed = true;");
        sb.AppendLine("          return () => {");
        sb.AppendLine("            if (!subscribed) return;");
        sb.AppendLine("            subscribed = false;");
        sb.AppendLine("            listeners.delete(entry);");
        sb.AppendLine("            if (listeners.size === 0 && active) deactivate();");
        sb.AppendLine("          };");
        sb.AppendLine("        };");
        sb.AppendLine("        const close = () => {");
        sb.AppendLine("          if (closed) return;");
        sb.AppendLine("          deactivate();");
        sb.AppendLine("          closed = true;");
        sb.AppendLine("          pendingDeltas = null;");
        sb.AppendLine("          optimisticLogs.clear();");
        sb.AppendLine("          listeners.clear();");
        sb.AppendLine("        };");
        sb.AppendLine("        const store = { subscribe, getSnapshot, refresh, close };");
        sb.AppendLine("        if (cfg.canWrite || cfg.canPatch || cfg.canDelete) {");
        sb.AppendLine("          store.mutateOptimistic = async (apply, action) => {");
        sb.AppendLine("            if (closed) throw new Error(\"This watch() store is closed; create a new one with watch().\");");
        sb.AppendLine("            const previous = snapshot.items;");
        sb.AppendLine("            const optimistic = freezeItems(apply(previous));");
        sb.AppendLine("            const concurrent = optimisticLogs.size > 0;");
        sb.AppendLine("            for (const other of optimisticLogs) other.concurrent = true;");
        sb.AppendLine("            const log = { apply, deltas: [], superseded: false, concurrent };");
        sb.AppendLine("            optimisticLogs.add(log);");
        sb.AppendLine("            publish({ items: optimistic });");
        sb.AppendLine("            let result;");
        sb.AppendLine("            try {");
        sb.AppendLine("              try {");
        sb.AppendLine("                result = await action();");
        sb.AppendLine("              } finally {");
        sb.AppendLine("                optimisticLogs.delete(log);");
        sb.AppendLine("              }");
        sb.AppendLine("            } catch (err) {");
        sb.AppendLine("              if (closed) throw err;");
        sb.AppendLine("              if (log.superseded || log.concurrent) {");
        sb.AppendLine("                publish({ error: err });");
        sb.AppendLine("                await refresh().catch(() => undefined);");
        sb.AppendLine("                if (!closed) publish({ error: err });");
        sb.AppendLine("              } else {");
        sb.AppendLine("                let items = previous;");
        sb.AppendLine("                for (const delta of log.deltas) items = applyDelta(items, delta);");
        sb.AppendLine("                publish({ items: freezeItems(items), error: err });");
        sb.AppendLine("              }");
        sb.AppendLine("              throw err;");
        sb.AppendLine("            }");
        sb.AppendLine("            if (closed) return result;");
        sb.AppendLine("            if (snapshot.connected) {");
        sb.AppendLine("              if (snapshot.error !== null) publish({ error: null });");
        sb.AppendLine("            } else {");
        sb.AppendLine("              await refresh().catch(() => undefined);");
        sb.AppendLine("            }");
        sb.AppendLine("            return result;");
        sb.AppendLine("          };");
        sb.AppendLine("        }");
        sb.AppendLine("        return store;");
        sb.AppendLine("      };");
        sb.AppendLine("    }");
        sb.AppendLine("    return api;");
        sb.AppendLine("  }");
        sb.AppendLine();
        sb.AppendLine("  return {");

        foreach (var entity in entities)
        {
            var verbsJson = JsonSerializer.Serialize(entity.TransitionVerbs);
            sb.Append("    ")
              .Append(entity.CollectionName)
              .Append(": createEntityClient({ route: ")
              .Append(JsonSerializer.Serialize(entity.RoutePrefix))
              .Append(", canList: ").Append(BoolJs(entity.CanList))
              .Append(", canGet: ").Append(BoolJs(entity.CanGet))
              .Append(", canQuery: ").Append(BoolJs(entity.CanQuery))
              .Append(", canWrite: ").Append(BoolJs(entity.CanWrite))
              .Append(", canPatch: ").Append(BoolJs(entity.CanPatch))
              .Append(", canDelete: ").Append(BoolJs(entity.CanDelete))
              .Append(", hasSearch: ").Append(BoolJs(entity.HasSearch))
              .Append(", hasStream: ").Append(BoolJs(entity.HasStream))
              .Append(", streamRoute: ").Append(entity.StreamRoute is null ? "null" : JsonSerializer.Serialize(entity.StreamRoute))
              .Append(", hasVersion: ").Append(BoolJs(entity.HasVersion))
              .Append(", verbs: ").Append(verbsJson)
              .AppendLine(" }),");
        }

        sb.AppendLine("    commands: {");
        foreach (var cmd in commands)
        {
            var rpJson = JsonSerializer.Serialize(cmd.RouteParams.Select(static r => new
            {
                paramName = r.ParamName,
                wireName = r.WireName,
                clrName = r.ClrName
            }));
            sb.Append("      ")
              .Append(cmd.FunctionName)
              .Append(": (payload, opts) => { const { path, body } = buildRoutePath(")
              .Append(JsonSerializer.Serialize(cmd.Route))
              .Append(", payload, ")
              .Append(rpJson)
              .Append("); return request(")
              .Append(JsonSerializer.Serialize(cmd.HttpMethod))
              .Append(", path, { body, headers: { \"Idempotency-Key\": opts?.idempotencyKey ?? nextIdempotencyKey(), ...(opts?.headers ?? {}) }, signal: opts?.signal }); },")
              .AppendLine();
        }
        sb.AppendLine("    },");
        sb.AppendLine("  };");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export const koan = createKoanClient();");
        sb.AppendLine("export default koan;");

        return sb.ToString();
    }

    private static string EmitDeclarations(
        IReadOnlyList<EntitySurfaceDescriptor> entities,
        IReadOnlyList<CommandSurfaceDescriptor> commands)
    {
        var typeEmitter = new TypeScriptSchemaEmitter();

        var entityTypeNames = new Dictionary<EntitySurfaceDescriptor, (string ReadName, string InputName, string ListItemName)>();
        foreach (var entity in entities)
        {
            var readName = typeEmitter.RegisterEntityReadType(entity.EntityType);
            var inputName = typeEmitter.RegisterEntityInputType(entity.EntityType, readName);
            var listItemName = entity.SummaryType is not null
                ? typeEmitter.RegisterModelType(entity.SummaryType)
                : readName;
            entityTypeNames[entity] = (readName, inputName, listItemName);
        }

        var commandTypeNames = new Dictionary<CommandSurfaceDescriptor, (string InputName, string ResultName)>();
        foreach (var cmd in commands)
        {
            var inputName = typeEmitter.RegisterCommandInputType(cmd.CommandType);
            var resultName = cmd.SuccessStatusCode == 204
                ? "void"
                : typeEmitter.ResolveTypeRef(cmd.ResultType);
            commandTypeNames[cmd] = (inputName, resultName);
        }

        var sb = new StringBuilder(4096);
        sb.AppendLine("// Generated by Koan.Web (WEB-0094) — TypeScript declarations for /_koan/client.mjs.");
        sb.AppendLine();
        sb.AppendLine("export interface KoanProblemDetails {");
        sb.AppendLine("  status: number;");
        sb.AppendLine("  title?: string;");
        sb.AppendLine("  detail?: string;");
        sb.AppendLine("  kind?: string;");
        sb.AppendLine("  word?: string;");
        sb.AppendLine("  errors?: Record<string, string[]>;");
        sb.AppendLine("  [key: string]: unknown;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export declare class KoanApiError extends Error {");
        sb.AppendLine("  readonly status: number;");
        sb.AppendLine("  readonly title?: string;");
        sb.AppendLine("  readonly detail?: string;");
        sb.AppendLine("  readonly word?: string;");
        sb.AppendLine("  readonly kind?: string;");
        sb.AppendLine("  readonly errors?: Record<string, string[]>;");
        sb.AppendLine("  readonly problem?: KoanProblemDetails;");
        sb.AppendLine("  constructor(status: number, problem?: KoanProblemDetails, fallbackMessage?: string);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanClientOptions {");
        sb.AppendLine("  baseUrl?: string;");
        sb.AppendLine("  credentials?: RequestCredentials;");
        sb.AppendLine("  headers?: Record<string, string> | (() => Record<string, string> | Promise<Record<string, string>>);");
        sb.AppendLine("  tenant?: string;");
        sb.AppendLine("  fetch?: typeof globalThis.fetch;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanRequestOptions {");
        sb.AppendLine("  headers?: Record<string, string>;");
        sb.AppendLine("  signal?: AbortSignal;");
        sb.AppendLine("  ifMatch?: string;");
        sb.AppendLine("  params?: Record<string, unknown>;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanCommandOptions {");
        sb.AppendLine("  headers?: Record<string, string>;");
        sb.AppendLine("  signal?: AbortSignal;");
        sb.AppendLine("  idempotencyKey?: string;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanJsonPatchOp {");
        sb.AppendLine("  op: \"add\" | \"remove\" | \"replace\" | \"move\" | \"copy\" | \"test\";");
        sb.AppendLine("  path: string;");
        sb.AppendLine("  from?: string;");
        sb.AppendLine("  value?: unknown;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanKeysetPage<T> {");
        sb.AppendLine("  items: T[];");
        sb.AppendLine("  next?: string | null;");
        sb.AppendLine("  hasMore: boolean;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanSearchHit<T> {");
        sb.AppendLine("  item: T;");
        sb.AppendLine("  score: number;");
        sb.AppendLine("  snippet?: string;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanLiveEvent<T> {");
        sb.AppendLine("  type: \"snapshot\" | \"upserted\" | \"deleted\";");
        sb.AppendLine("  items: T[];");
        sb.AppendLine("  key?: string;");
        sb.AppendLine("  data?: T | null;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanLiveSubscription<T> {");
        sb.AppendLine("  close(): void;");
        sb.AppendLine("  refresh(): Promise<T[]>;");
        sb.AppendLine("  readonly items: T[];");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanWatchSnapshot<T> {");
        sb.AppendLine("  readonly items: readonly T[];");
        sb.AppendLine("  readonly loading: boolean;");
        sb.AppendLine("  readonly error: unknown;");
        sb.AppendLine("  readonly connected: boolean;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanWatchStore<T> {");
        sb.AppendLine("  subscribe(listener: (snapshot: KoanWatchSnapshot<T>) => void): () => void;");
        sb.AppendLine("  getSnapshot(): KoanWatchSnapshot<T>;");
        sb.AppendLine("  refresh(): Promise<readonly T[]>;");
        sb.AppendLine("  close(): void;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export interface KoanWritableWatchStore<T> extends KoanWatchStore<T> {");
        sb.AppendLine("  mutateOptimistic<R>(apply: (items: readonly T[]) => readonly T[], action: () => Promise<R>): Promise<R>;");
        sb.AppendLine("}");
        sb.AppendLine();

        typeEmitter.AppendEmittedDeclarations(sb);

        sb.AppendLine("export interface KoanClient {");
        foreach (var entity in entities)
        {
            var (readName, inputName, listItemName) = entityTypeNames[entity];
            var idTsType = EntityDescriptor.TryFor(entity.EntityType, out var shape)
                ? typeEmitter.ResolveTypeRef(shape.KeyType)
                : "string";

            sb.Append("  ").Append(entity.CollectionName).AppendLine(": {");
            if (entity.CanList)
            {
                var listReturn = entity.IsKeyset ? $"KoanKeysetPage<{listItemName}>" : $"{listItemName}[]";
                sb.AppendLine($"    list(params?: Record<string, unknown>): Promise<{listReturn}>;");
            }
            if (entity.CanGet)
            {
                sb.AppendLine($"    get(id: {idTsType}, params?: Record<string, unknown>): Promise<{readName}>;");
            }
            if (entity.CanQuery)
            {
                sb.AppendLine($"    where(filter: Record<string, unknown> | string, params?: Record<string, unknown>): Promise<{readName}[]>;");
            }
            if (entity.HasSearch)
            {
                sb.AppendLine($"    search(q: string, params?: Record<string, unknown>): Promise<KoanSearchHit<{readName}>[]>;");
            }
            if (entity.CanWrite)
            {
                sb.AppendLine($"    create(entity: {inputName}, opts?: KoanRequestOptions): Promise<{readName}>;");
                sb.AppendLine($"    update(id: {idTsType}, entity: {inputName} | {readName}, opts?: KoanRequestOptions): Promise<{readName}>;");
                sb.AppendLine($"    save(entity: {inputName} | {readName}, opts?: KoanRequestOptions): Promise<{readName}>;");
            }
            if (entity.CanPatch)
            {
                sb.AppendLine($"    patch(id: {idTsType}, delta: Partial<{inputName}> | KoanJsonPatchOp[], opts?: KoanRequestOptions): Promise<{readName}>;");
            }
            if (entity.CanDelete)
            {
                sb.AppendLine($"    remove(id: {idTsType} | {readName}, opts?: KoanRequestOptions): Promise<{readName}>;");
            }
            if (entity.CanWrite || entity.TransitionVerbs.Length > 0)
            {
                var verbType = entity.TransitionVerbs.Length > 0
                    ? string.Join(" | ", entity.TransitionVerbs.Select(static v => JsonSerializer.Serialize(v)))
                    : "string";
                sb.AppendLine($"    transition(id: {idTsType}, verb: {verbType}, body?: Record<string, unknown>, opts?: KoanRequestOptions): Promise<{readName}>;");
                if (entity.TransitionVerbs.Length > 0)
                {
                    sb.AppendLine("    transitions: {");
                    foreach (var verb in entity.TransitionVerbs)
                    {
                        sb.AppendLine($"      {FormatPropertyKey(verb)}(id: {idTsType}, body?: Record<string, unknown>, opts?: KoanRequestOptions): Promise<{readName}>;");
                    }
                    sb.AppendLine("    };");
                }
            }
            if (entity.CanList)
            {
                sb.AppendLine($"    live(onChange: (items: {listItemName}[], event: KoanLiveEvent<{listItemName}>) => void, params?: Record<string, unknown>): KoanLiveSubscription<{listItemName}>;");
                var watchStoreName = entity.CanWrite || entity.CanPatch || entity.CanDelete
                    ? "KoanWritableWatchStore"
                    : "KoanWatchStore";
                sb.AppendLine($"    watch(params?: Record<string, unknown>): {watchStoreName}<{listItemName}>;");
            }
            sb.AppendLine("  };");
        }

        sb.AppendLine("  commands: {");
        foreach (var cmd in commands)
        {
            var (inputName, resultName) = commandTypeNames[cmd];
            sb.AppendLine($"    {cmd.FunctionName}(payload: {inputName}, opts?: KoanCommandOptions): Promise<{resultName}>;");
        }
        sb.AppendLine("  };");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export declare function createKoanClient(options?: KoanClientOptions): KoanClient;");
        sb.AppendLine("export declare const koan: KoanClient;");
        sb.AppendLine("export default koan;");

        return sb.ToString();
    }

    private sealed class TypeScriptSchemaEmitter
    {
        private readonly NullabilityInfoContext _nullability = new();
        private readonly HashSet<string> _usedTypeNames = new(StringComparer.Ordinal);
        private readonly Dictionary<Type, string> _modelNames = new();
        private readonly List<string> _declarations = [];

        public string RegisterEntityReadType(Type entityType)
        {
            if (_modelNames.TryGetValue(entityType, out var existing))
            {
                return existing;
            }

            var name = AllocateTypeName(StripGenericArity(entityType.Name));
            _modelNames[entityType] = name;

            var lines = new List<string>();
            var props = GetInspectableProperties(entityType);
            foreach (var prop in props)
            {
                var policy = FieldPolicy.Resolve(prop);
                if (IsOmittedEverywhere(prop, policy) || (policy.IsPrivileged && policy.Wire == WirePolicy.WriteOnly))
                {
                    continue;
                }

                var wireName = ResolveWireName(prop);
                var tsType = ResolvePropertyTypeRef(prop, out var isNullable);
                var readonlyPrefix = IsTimestampProperty(prop) ? "readonly " : "";
                var optionalMarker = isNullable ? "?" : "";
                var nullSuffix = isNullable ? " | null" : "";
                lines.Add($"  {readonlyPrefix}{FormatPropertyKey(wireName)}{optionalMarker}: {tsType}{nullSuffix};");
            }
            lines.Add("  readonly $etag?: string;");

            var sb = new StringBuilder();
            sb.AppendLine($"export interface {name} {{");
            foreach (var line in lines) sb.AppendLine(line);
            sb.AppendLine("}");
            _declarations.Add(sb.ToString());
            return name;
        }

        public string RegisterEntityInputType(Type entityType, string readTypeName)
        {
            var inputName = AllocateTypeName($"{readTypeName}Input");
            var idPropName = EntityDescriptor.TryFor(entityType, out var shape) ? shape.Identity.Name : "Id";

            var lines = new List<string>();
            foreach (var prop in GetInspectableProperties(entityType))
            {
                if (!prop.CanWrite) continue;
                var policy = FieldPolicy.Resolve(prop);
                if (IsOmittedEverywhere(prop, policy))
                {
                    continue;
                }

                var wireName = ResolveWireName(prop);
                var tsType = ResolvePropertyTypeRef(prop, out var isNullable);
                var isTimestamp = IsTimestampProperty(prop);
                var isId = string.Equals(prop.Name, idPropName, StringComparison.Ordinal);
                var isRequired = !isId && !isTimestamp && prop.IsDefined(typeof(RequiredAttribute), inherit: true);
                var readonlyPrefix = isTimestamp ? "readonly " : "";
                var optionalMarker = isRequired ? "" : "?";
                var nullSuffix = isNullable ? " | null" : "";

                if (policy.IsPrivileged && policy.Wire == WirePolicy.WriteOnly)
                {
                    lines.Add("  /** @writeOnly */");
                }
                lines.Add($"  {readonlyPrefix}{FormatPropertyKey(wireName)}{optionalMarker}: {tsType}{nullSuffix};");
            }

            var sb = new StringBuilder();
            sb.AppendLine($"export interface {inputName} {{");
            foreach (var line in lines) sb.AppendLine(line);
            sb.AppendLine("}");
            _declarations.Add(sb.ToString());
            return inputName;
        }

        public string RegisterCommandInputType(Type commandType)
        {
            var baseName = StripGenericArity(commandType.Name);
            var name = AllocateTypeName(baseName.EndsWith("Input", StringComparison.Ordinal) ? baseName : $"{baseName}Input");
            var ctorParams = ResolvePrimaryConstructor(commandType)?.GetParameters() ?? [];

            var lines = new List<string>();
            var emittedClrNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var prop in GetInspectableProperties(commandType))
            {
                var policy = FieldPolicy.Resolve(prop);
                if (IsOmittedEverywhere(prop, policy)) continue;

                emittedClrNames.Add(prop.Name);
                var matchingParam = ctorParams.FirstOrDefault(p => string.Equals(p.Name, prop.Name, StringComparison.OrdinalIgnoreCase));
                var wireName = matchingParam?.GetCustomAttributes(true).OfType<IModelNameProvider>().FirstOrDefault(n => !string.IsNullOrEmpty(n.Name))?.Name
                    ?? ResolveWireName(prop);
                var tsType = ResolvePropertyTypeRef(prop, out var isNullable);
                var hasDefault = matchingParam?.HasDefaultValue == true;
                var isRequired = !isNullable && !hasDefault && prop.IsDefined(typeof(RequiredAttribute), inherit: true);
                var optionalMarker = isRequired ? "" : "?";
                var nullSuffix = isNullable ? " | null" : "";
                if (policy.IsPrivileged && policy.Wire == WirePolicy.WriteOnly)
                {
                    lines.Add("  /** @writeOnly */");
                }
                lines.Add($"  {FormatPropertyKey(wireName)}{optionalMarker}: {tsType}{nullSuffix};");
            }

            foreach (var param in ctorParams)
            {
                if (string.IsNullOrWhiteSpace(param.Name) || !emittedClrNames.Add(param.Name)) continue;
                var wireName = param.GetCustomAttributes(true).OfType<IModelNameProvider>().FirstOrDefault(n => !string.IsNullOrEmpty(n.Name))?.Name
                    ?? JsonNamingPolicy.CamelCase.ConvertName(param.Name);
                var isNullable = IsParameterNullable(param, out var underlying);
                var tsType = ResolveTypeRef(underlying);
                var isRequired = !isNullable && !param.HasDefaultValue;
                var optionalMarker = isRequired ? "" : "?";
                var nullSuffix = isNullable ? " | null" : "";
                lines.Add($"  {FormatPropertyKey(wireName)}{optionalMarker}: {tsType}{nullSuffix};");
            }

            var sb = new StringBuilder();
            sb.AppendLine($"export interface {name} {{");
            foreach (var line in lines) sb.AppendLine(line);
            sb.AppendLine("}");
            _declarations.Add(sb.ToString());
            return name;
        }

        public string RegisterModelType(Type type)
        {
            if (_modelNames.TryGetValue(type, out var existing))
            {
                return existing;
            }

            var name = AllocateTypeName(StripGenericArity(type.Name));
            _modelNames[type] = name;

            var lines = new List<string>();
            foreach (var prop in GetInspectableProperties(type))
            {
                var policy = FieldPolicy.Resolve(prop);
                if (IsOmittedEverywhere(prop, policy) || (policy.IsPrivileged && policy.Wire == WirePolicy.WriteOnly))
                {
                    continue;
                }

                var wireName = ResolveWireName(prop);
                var tsType = ResolvePropertyTypeRef(prop, out var isNullable);
                var readonlyPrefix = IsTimestampProperty(prop) ? "readonly " : "";
                var optionalMarker = isNullable ? "?" : "";
                var nullSuffix = isNullable ? " | null" : "";
                lines.Add($"  {readonlyPrefix}{FormatPropertyKey(wireName)}{optionalMarker}: {tsType}{nullSuffix};");
            }

            var sb = new StringBuilder();
            sb.AppendLine($"export interface {name} {{");
            foreach (var line in lines) sb.AppendLine(line);
            sb.AppendLine("}");
            _declarations.Add(sb.ToString());
            return name;
        }

        public string ResolveTypeRef(Type clrType)
        {
            var nonNull = Nullable.GetUnderlyingType(clrType) ?? clrType;

            if (nonNull == typeof(void)) return "void";
            if (nonNull == typeof(string)
                || nonNull == typeof(char)
                || nonNull == typeof(Guid)
                || nonNull == typeof(Uri)
                || nonNull == typeof(DateTime)
                || nonNull == typeof(DateTimeOffset)
                || nonNull == typeof(DateOnly)
                || nonNull == typeof(TimeOnly)
                || nonNull == typeof(TimeSpan)
                || nonNull == typeof(byte[]))
            {
                return "string";
            }

            if (nonNull == typeof(bool)) return "boolean";

            if (nonNull == typeof(byte)
                || nonNull == typeof(sbyte)
                || nonNull == typeof(short)
                || nonNull == typeof(ushort)
                || nonNull == typeof(int)
                || nonNull == typeof(uint)
                || nonNull == typeof(long)
                || nonNull == typeof(ulong)
                || nonNull == typeof(float)
                || nonNull == typeof(double)
                || nonNull == typeof(decimal)
                || nonNull == typeof(Half))
            {
                return "number";
            }

            if (nonNull.IsEnum)
            {
                if (nonNull.IsDefined(typeof(FlagsAttribute), inherit: false))
                {
                    return "string";
                }

                var members = nonNull.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Select(static f =>
                    {
                        var wire = f.GetCustomAttribute<JsonStringEnumMemberNameAttribute>(false)?.Name
                            ?? f.GetCustomAttribute<System.Runtime.Serialization.EnumMemberAttribute>(false)?.Value
                            ?? f.Name;
                        return JsonSerializer.Serialize(wire);
                    })
                    .ToArray();
                return members.Length > 0 ? string.Join(" | ", members) : "string";
            }

            if (TryGetDictionaryTypes(nonNull, out _, out var valType))
            {
                return $"Record<string, {ResolveTypeRef(valType)}>";
            }

            if (TryGetEnumerableElementType(nonNull, out var elementType))
            {
                var elemTs = ResolveTypeRef(elementType);
                return elemTs.Contains('|', StringComparison.Ordinal) ? $"({elemTs})[]" : $"{elemTs}[]";
            }

            if (nonNull == typeof(object)
                || typeof(System.Text.Json.Nodes.JsonNode).IsAssignableFrom(nonNull)
                || nonNull == typeof(JsonElement)
                || nonNull == typeof(JsonDocument))
            {
                return nonNull == typeof(System.Text.Json.Nodes.JsonObject)
                    ? "Record<string, unknown>"
                    : "unknown";
            }

            if (nonNull.IsClass || (nonNull.IsValueType && !nonNull.IsPrimitive))
            {
                return RegisterModelType(nonNull);
            }

            return "unknown";
        }

        public void AppendEmittedDeclarations(StringBuilder sb)
        {
            foreach (var decl in _declarations)
            {
                sb.AppendLine(decl);
            }
        }

        private string ResolvePropertyTypeRef(PropertyInfo prop, out bool isNullable)
        {
            var underlying = Nullable.GetUnderlyingType(prop.PropertyType);
            if (underlying is not null)
            {
                isNullable = true;
                return ResolveTypeRef(underlying);
            }

            if (!prop.PropertyType.IsValueType)
            {
                var info = _nullability.Create(prop);
                isNullable = info.ReadState == NullabilityState.Nullable;
            }
            else
            {
                isNullable = false;
            }

            return ResolveTypeRef(prop.PropertyType);
        }

        private bool IsParameterNullable(ParameterInfo param, out Type underlyingType)
        {
            var underlying = Nullable.GetUnderlyingType(param.ParameterType);
            if (underlying is not null)
            {
                underlyingType = underlying;
                return true;
            }

            underlyingType = param.ParameterType;
            if (!param.ParameterType.IsValueType)
            {
                var info = _nullability.Create(param);
                return info.ReadState == NullabilityState.Nullable;
            }

            return false;
        }

        private string AllocateTypeName(string rawName)
        {
            var clean = SanitizeTypeIdentifier(rawName);
            if (_usedTypeNames.Add(clean))
            {
                return clean;
            }

            var index = 2;
            while (!_usedTypeNames.Add($"{clean}{index}"))
            {
                index++;
            }
            return $"{clean}{index}";
        }

        private static PropertyInfo[] GetInspectableProperties(Type type)
            => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(static p => p.GetIndexParameters().Length == 0 && p.CanRead)
                .Where(static p =>
                {
                    var ji = p.GetCustomAttribute<JsonIgnoreAttribute>(inherit: true);
                    return ji is null || ji.Condition != JsonIgnoreCondition.Always;
                })
                .ToArray();

        private static bool IsOmittedEverywhere(PropertyInfo prop, FieldPolicy policy)
            => prop.IsDefined(typeof(IgnoreStorageAttribute), inherit: true)
               || prop.IsDefined(typeof(NotMappedAttribute), inherit: true)
               || (policy.IsPrivileged && policy.Wire == WirePolicy.Redact);

        private static bool IsTimestampProperty(PropertyInfo prop)
            => prop.IsDefined(typeof(Koan.Data.Abstractions.Annotations.TimestampAttribute), inherit: true)
               || prop.IsDefined(typeof(System.ComponentModel.DataAnnotations.TimestampAttribute), inherit: true);

        private static ConstructorInfo? ResolvePrimaryConstructor(Type type)
            => type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .Where(c =>
                {
                    var parameters = c.GetParameters();
                    return !(parameters.Length == 1 && parameters[0].ParameterType == type);
                })
                .OrderByDescending(static c => c.GetParameters().Length)
                .FirstOrDefault();

        private static bool TryGetDictionaryTypes(Type type, out Type keyType, out Type valueType)
        {
            if (type.IsGenericType)
            {
                var def = type.GetGenericTypeDefinition();
                if (def == typeof(Dictionary<,>) || def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
                {
                    var args = type.GetGenericArguments();
                    keyType = args[0];
                    valueType = args[1];
                    return true;
                }
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (iface.IsGenericType)
                {
                    var def = iface.GetGenericTypeDefinition();
                    if (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
                    {
                        var args = iface.GetGenericArguments();
                        keyType = args[0];
                        valueType = args[1];
                        return true;
                    }
                }
            }

            keyType = null!;
            valueType = null!;
            return false;
        }

        private static bool TryGetEnumerableElementType(Type type, out Type elementType)
        {
            if (type == typeof(string) || type == typeof(byte[]))
            {
                elementType = null!;
                return false;
            }

            if (type.IsArray)
            {
                elementType = type.GetElementType()!;
                return true;
            }

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elementType = type.GetGenericArguments()[0];
                return true;
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    elementType = iface.GetGenericArguments()[0];
                    return true;
                }
            }

            elementType = null!;
            return false;
        }
    }

    private static string ResolveWireName(PropertyInfo prop)
        => prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
           ?? JsonNamingPolicy.CamelCase.ConvertName(prop.Name);

    private static string DeriveCollectionName(string routePrefix, Type controllerType)
    {
        var lastSegment = routePrefix.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (!string.IsNullOrWhiteSpace(lastSegment))
        {
            return ToCamelCaseIdentifier(lastSegment);
        }

        var stripped = StripSuffixIgnoreCase(StripGenericArity(controllerType.Name), "Controller");
        return ToCamelCaseIdentifier(stripped);
    }

    private static string EnsureUniqueIdentifier(string candidate, HashSet<string> used)
    {
        if (used.Add(candidate))
        {
            return candidate;
        }

        var idx = 2;
        while (!used.Add($"{candidate}{idx}"))
        {
            idx++;
        }
        return $"{candidate}{idx}";
    }

    private static string ToCamelCaseIdentifier(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "items";
        }

        var parts = raw.Split(['-', '_', '.', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            var part = new string(parts[i].Where(static c => char.IsLetterOrDigit(c) || c == '$').ToArray());
            if (part.Length == 0) continue;

            if (sb.Length == 0)
            {
                sb.Append(JsonNamingPolicy.CamelCase.ConvertName(part));
            }
            else
            {
                sb.Append(char.ToUpperInvariant(part[0])).Append(part[1..]);
            }
        }

        var identifier = sb.Length > 0 ? sb.ToString() : "items";
        if (char.IsDigit(identifier[0]))
        {
            identifier = "_" + identifier;
        }

        if (JsReservedWords.Contains(identifier))
        {
            identifier += "Client";
        }

        return identifier;
    }

    private static string SanitizeTypeIdentifier(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '$')
            {
                sb.Append(ch);
            }
        }

        var clean = sb.Length > 0 ? sb.ToString() : "KoanModel";
        if (char.IsDigit(clean[0]))
        {
            clean = "_" + clean;
        }
        return clean;
    }

    private static string FormatPropertyKey(string key)
    {
        if (key.Length == 0) return "\"\"";
        var valid = (char.IsLetter(key[0]) || key[0] == '_' || key[0] == '$')
            && key.All(static c => char.IsLetterOrDigit(c) || c == '_' || c == '$');
        return valid ? key : JsonSerializer.Serialize(key);
    }

    private static string NormalizeRoutePrefix(string template)
    {
        var trimmed = template.Trim().Trim('/');
        return trimmed.Length == 0 ? "/" : "/" + trimmed;
    }

    private static string StripSuffixIgnoreCase(string value, string suffix)
        => value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && value.Length > suffix.Length
            ? value[..^suffix.Length]
            : value;

    private static string StripGenericArity(string name)
    {
        var tick = name.IndexOf('`');
        return tick >= 0 ? name[..tick] : name;
    }

    private static string ToKebabCase(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var sb = new StringBuilder(value.Length + 4);
        foreach (var c in value)
        {
            if (char.IsUpper(c) && sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static string BoolJs(bool value) => value ? "true" : "false";

    private sealed record EntitySurfaceDescriptor(
        string CollectionName,
        Type EntityType,
        Type? SummaryType,
        string RoutePrefix,
        bool CanList,
        bool CanGet,
        bool CanQuery,
        bool CanWrite,
        bool CanPatch,
        bool CanDelete,
        bool HasSearch,
        bool HasStream,
        string? StreamRoute,
        bool HasVersion,
        bool IsKeyset,
        string[] TransitionVerbs);

    private sealed record CommandRouteParam(string ParamName, string WireName, string ClrName);

    private sealed record CommandSurfaceDescriptor(
        string FunctionName,
        Type CommandType,
        Type ResultType,
        string HttpMethod,
        string Route,
        int SuccessStatusCode,
        IReadOnlyList<CommandRouteParam> RouteParams);
}
