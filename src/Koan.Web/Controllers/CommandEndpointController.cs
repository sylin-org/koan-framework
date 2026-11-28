using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Core.Json;
using Koan.Core.Security;
using Koan.Data.Core.Commands;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Web.Controllers;

/// <summary>
/// Auto-projected MVC controller backing a <see cref="CommandAttribute"/>-decorated <see cref="ICommand{TResult}"/>.
/// </summary>
internal sealed class CommandEndpointController<TCommand, TResult> : ControllerBase
    where TCommand : class, ICommand<TResult>
{
    private static readonly CommandAttribute CommandAttr = typeof(TCommand).GetCustomAttribute<CommandAttribute>(inherit: false)
        ?? throw new InvalidOperationException($"Command '{typeof(TCommand).FullName}' does not carry [Command].");

    private static readonly RoutePattern Pattern = RoutePatternFactory.Parse(CommandAttr.Route);
    private static readonly ConstructorInfo? PrimaryConstructor = ResolvePrimaryConstructor();
    private static readonly IReadOnlyList<MemberBinding> Members = BuildMemberBindings();

    public async Task<IActionResult> Execute(CancellationToken ct)
    {
        var jsonOptions = HttpContext.RequestServices.GetService<IOptions<JsonOptions>>()?.Value.JsonSerializerOptions
            ?? KoanJson.WireOptions;

        var (payload, bodyFailure) = await ReadPayloadAsync(jsonOptions, ct).ConfigureAwait(false);
        if (bodyFailure is not null)
        {
            return bodyFailure;
        }

        if (OverlayRouteValues(payload!, jsonOptions) is { } routeFailure)
        {
            return routeFailure;
        }

        var idempotencyKey = Request.Headers.TryGetValue("Idempotency-Key", out var idemValues)
            ? idemValues.FirstOrDefault()?.Trim()
            : null;
        var hasIdempotency = !string.IsNullOrWhiteSpace(idempotencyKey);
        ICommandIdempotencyStore? store = null;
        string? storeKey = null;
        string? payloadHash = null;
        TimeSpan ttl = default;

        if (hasIdempotency)
        {
            store = HttpContext.RequestServices.GetRequiredService<ICommandIdempotencyStore>();
            var subject = AuthSubject.Id(User) ?? "anon";
            storeKey = $"{typeof(TCommand).FullName ?? typeof(TCommand).Name}:{subject}:{idempotencyKey}";
            payloadHash = ComputePayloadHash(CommandAttr.HttpMethod, Request.Path.Value ?? CommandAttr.Route, payload!);
            ttl = TimeSpan.FromSeconds(Math.Max(1, CommandAttr.IdempotencyTtlSeconds));

            var acquire = await store.TryAcquireAsync(storeKey, payloadHash, ttl, ct).ConfigureAwait(false);
            switch (acquire.Status)
            {
                case CommandIdempotencyAcquireStatus.InProgress:
                    return new Problem(
                        StatusCodes.Status409Conflict,
                        "A request with this Idempotency-Key is currently in progress.",
                        "idempotency-in-progress").ToResult();

                case CommandIdempotencyAcquireStatus.Conflict:
                    return new Problem(
                        StatusCodes.Status409Conflict,
                        "The Idempotency-Key has already been used with a different request payload.",
                        "idempotency-conflict").ToResult();

                case CommandIdempotencyAcquireStatus.Replay:
                    Response.Headers["Idempotent-Replayed"] = "true";
                    return BuildReplayResult(acquire.ReplayResponse!);
            }
        }

        try
        {
            var contextBuilder = HttpContext.RequestServices.GetService<EntityRequestContextBuilder>();
            var effectiveUser = contextBuilder?.Build(new QueryOptions(), ct, HttpContext).User ?? User;
            var fieldAccess = await FieldAccess.Prepare(typeof(TCommand), HttpContext.RequestServices, effectiveUser, ct).ConfigureAwait(false);

            if (fieldAccess.RequiresGuardedSerialization)
            {
                try
                {
                    fieldAccess.DemandReplacement();
                }
                catch (UnauthorizedAccessException ex)
                {
                    await AbandonIfAcquired(store, storeKey, payloadHash).ConfigureAwait(false);
                    return new Problem(StatusCodes.Status403Forbidden, ex.Message, KoanWebConstants.Codes.FieldAccess.Denied).ToResult();
                }
            }

            var deserializeOptions = fieldAccess.CreateSerializerOptions(jsonOptions);
            if (!deserializeOptions.PropertyNameCaseInsensitive)
            {
                var copy = new JsonSerializerOptions(deserializeOptions) { PropertyNameCaseInsensitive = true };
                deserializeOptions = copy;
            }

            TCommand? command;
            try
            {
                command = payload!.Deserialize<TCommand>(deserializeOptions);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                await AbandonIfAcquired(store, storeKey, payloadHash).ConfigureAwait(false);
                return this.Refused(Reason.Invalid(ex.Message));
            }

            if (command is null)
            {
                await AbandonIfAcquired(store, storeKey, payloadHash).ConfigureAwait(false);
                return this.Refused(Reason.Invalid("Request body could not be bound to the command."));
            }

            if (ValidateCommand(command) is { } validationProblem)
            {
                await AbandonIfAcquired(store, storeKey, payloadHash).ConfigureAwait(false);
                return validationProblem;
            }

            var outcome = CommandAttr.StrictHold
                ? await command.Send(ct).ConfigureAwait(false)
                : await command.SendPortable(ct).ConfigureAwait(false);

            var actionResult = this.Answer(outcome, result =>
                CommandAttr.SuccessStatusCode == StatusCodes.Status204NoContent
                    ? StatusCode(StatusCodes.Status204NoContent)
                    : new ObjectResult(result) { StatusCode = CommandAttr.SuccessStatusCode });

            if (store is not null && storeKey is not null && payloadHash is not null)
            {
                var statusCode = StatusOf(actionResult);
                if (statusCode >= StatusCodes.Status500InternalServerError)
                {
                    await store.AbandonAsync(storeKey, payloadHash, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    var snapshot = await SnapshotResponseAsync(actionResult, statusCode, jsonOptions, effectiveUser, ct)
                        .ConfigureAwait(false);
                    await store.CompleteAsync(storeKey, payloadHash, snapshot, ttl, CancellationToken.None).ConfigureAwait(false);
                }
            }

            return actionResult;
        }
        catch
        {
            await AbandonIfAcquired(store, storeKey, payloadHash).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<(JsonObject? Payload, IActionResult? Failure)> ReadPayloadAsync(
        JsonSerializerOptions jsonOptions,
        CancellationToken ct)
    {
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(ct).ConfigureAwait(false);
            var obj = new JsonObject();
            foreach (var entry in form)
            {
                var binding = FindBinding(entry.Key);
                var targetName = binding?.WireName ?? entry.Key;
                var targetType = binding?.MemberType ?? typeof(string);
                var isEnumerable = targetType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(targetType);

                if (isEnumerable)
                {
                    var arr = new JsonArray();
                    foreach (var item in entry.Value)
                    {
                        arr.Add(JsonValue.Create(item));
                    }
                    obj[targetName] = arr;
                }
                else
                {
                    try
                    {
                        obj[targetName] = ScalarValueCoercer.Coerce(entry.Value.ToString(), targetType, jsonOptions);
                    }
                    catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException or NotSupportedException)
                    {
                        return (null, this.Refused(Reason.Invalid(targetName, $"'{targetName}' cannot take value '{entry.Value}'.")));
                    }
                }
            }

            return (obj, null);
        }

        Request.EnableBuffering();
        string rawBody;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true))
        {
            rawBody = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            if (Request.Body.CanSeek)
            {
                Request.Body.Position = 0;
            }
        }

        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return (new JsonObject(), null);
        }

        try
        {
            var node = JsonNode.Parse(rawBody);
            if (node is not JsonObject obj)
            {
                return (null, this.Refused(Reason.Invalid("Request body must be a JSON object.")));
            }

            return (obj, null);
        }
        catch (JsonException ex)
        {
            return (null, this.Refused(Reason.Invalid($"Invalid request body: {ex.Message}")));
        }
    }

    private IActionResult? OverlayRouteValues(JsonObject payload, JsonSerializerOptions jsonOptions)
    {
        foreach (var routeParam in Pattern.Parameters)
        {
            if (!Request.RouteValues.TryGetValue(routeParam.Name, out var rawValue) || rawValue is null)
            {
                continue;
            }

            var textValue = rawValue as string ?? Convert.ToString(rawValue, CultureInfo.InvariantCulture);
            if (textValue is null)
            {
                continue;
            }

            var binding = FindBinding(routeParam.Name);
            var targetName = binding?.WireName ?? routeParam.Name;
            var targetType = binding?.MemberType ?? typeof(string);

            RemoveCaseInsensitive(payload, routeParam.Name);
            if (!string.Equals(targetName, routeParam.Name, StringComparison.OrdinalIgnoreCase))
            {
                RemoveCaseInsensitive(payload, targetName);
            }

            try
            {
                payload[targetName] = ScalarValueCoercer.Coerce(textValue, targetType, jsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException or NotSupportedException)
            {
                return this.Refused(Reason.Invalid(targetName, $"'{targetName}' cannot take value '{textValue}'."));
            }
        }

        return null;
    }

    private IActionResult? ValidateCommand(TCommand command)
    {
        var results = new List<ValidationResult>();
        var context = new ValidationContext(command);
        Validator.TryValidateObject(command, context, results, validateAllProperties: true);

        if (PrimaryConstructor is not null)
        {
            foreach (var param in PrimaryConstructor.GetParameters())
            {
                var paramAttrs = param.GetCustomAttributes<ValidationAttribute>(inherit: true).ToArray();
                if (paramAttrs.Length == 0)
                {
                    continue;
                }

                var binding = param.Name is null ? null : FindBinding(param.Name);
                var prop = binding?.Property;
                var value = prop?.GetValue(command);

                foreach (var attr in paramAttrs)
                {
                    if (prop is not null && prop.GetCustomAttributes(attr.GetType(), inherit: true).Length > 0)
                    {
                        continue;
                    }

                    var memberContext = new ValidationContext(command)
                    {
                        MemberName = binding?.WireName ?? param.Name
                    };
                    var validationResult = attr.GetValidationResult(value, memberContext);
                    if (validationResult is not null && validationResult != ValidationResult.Success)
                    {
                        results.Add(validationResult);
                    }
                }
            }
        }

        if (results.Count == 0)
        {
            return null;
        }

        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var item in results)
        {
            var message = string.IsNullOrWhiteSpace(item.ErrorMessage) ? "The field is invalid." : item.ErrorMessage;
            var memberNames = item.MemberNames.Any() ? item.MemberNames : [""];
            foreach (var name in memberNames)
            {
                var key = string.IsNullOrEmpty(name) ? "" : ToCamelCase(name);
                if (!errors.TryGetValue(key, out var list))
                {
                    list = [];
                    errors[key] = list;
                }
                if (!list.Contains(message, StringComparer.Ordinal))
                {
                    list.Add(message);
                }
            }
        }

        var readonlyErrors = errors.ToDictionary(
            static kv => kv.Key,
            static kv => kv.Value.ToArray(),
            StringComparer.Ordinal);

        return new Problem(StatusCodes.Status400BadRequest, Errors: readonlyErrors).ToResult();
    }

    private async Task<CommandIdempotencyResponse> SnapshotResponseAsync(
        IActionResult actionResult,
        int statusCode,
        JsonSerializerOptions jsonOptions,
        System.Security.Claims.ClaimsPrincipal user,
        CancellationToken ct)
    {
        if (statusCode == StatusCodes.Status204NoContent)
        {
            return new CommandIdempotencyResponse(statusCode, "application/json; charset=utf-8", []);
        }

        if (actionResult is ObjectResult { Value: { } value })
        {
            JsonSerializerOptions serializeOptions;
            string contentType;
            if (value is Problem)
            {
                serializeOptions = jsonOptions;
                contentType = "application/problem+json; charset=utf-8";
            }
            else
            {
                var access = await FieldAccess.Prepare(value.GetType(), HttpContext.RequestServices, user, ct)
                    .ConfigureAwait(false);
                serializeOptions = access.CreateSerializerOptions(jsonOptions);
                contentType = "application/json; charset=utf-8";
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), serializeOptions);
            return new CommandIdempotencyResponse(statusCode, contentType, bytes);
        }

        return new CommandIdempotencyResponse(statusCode, "application/json; charset=utf-8", []);
    }

    private IActionResult BuildReplayResult(CommandIdempotencyResponse replay)
    {
        if (replay.Body.Length == 0)
        {
            return StatusCode(replay.StatusCode);
        }

        return new ContentResult
        {
            StatusCode = replay.StatusCode,
            ContentType = replay.ContentType,
            Content = Encoding.UTF8.GetString(replay.Body)
        };
    }

    private static Task AbandonIfAcquired(ICommandIdempotencyStore? store, string? storeKey, string? payloadHash)
        => store is not null && storeKey is not null && payloadHash is not null
            ? store.AbandonAsync(storeKey, payloadHash, CancellationToken.None).AsTask()
            : Task.CompletedTask;

    private static int StatusOf(IActionResult action) => action switch
    {
        ObjectResult objectResult => objectResult.StatusCode ?? StatusCodes.Status200OK,
        JsonResult jsonResult => jsonResult.StatusCode ?? StatusCodes.Status200OK,
        ContentResult contentResult => contentResult.StatusCode ?? StatusCodes.Status200OK,
        StatusCodeResult statusCodeResult => statusCodeResult.StatusCode,
        _ => StatusCodes.Status200OK
    };

    private static string ComputePayloadHash(string httpMethod, string path, JsonObject payload)
    {
        var canonical = CanonicalizeNode(payload);
        var input = $"{httpMethod}\n{path}\n{canonical}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    private static string CanonicalizeNode(JsonNode? node)
    {
        if (node is null)
        {
            return "null";
        }

        if (node is JsonObject obj)
        {
            var sb = new StringBuilder();
            sb.Append('{');
            var first = true;
            foreach (var kv in obj.OrderBy(static k => k.Key, StringComparer.Ordinal))
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(JsonSerializer.Serialize(kv.Key));
                sb.Append(':');
                sb.Append(CanonicalizeNode(kv.Value));
            }
            sb.Append('}');
            return sb.ToString();
        }

        if (node is JsonArray arr)
        {
            var sb = new StringBuilder();
            sb.Append('[');
            for (var i = 0; i < arr.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(CanonicalizeNode(arr[i]));
            }
            sb.Append(']');
            return sb.ToString();
        }

        return node.ToJsonString();
    }

    private static void RemoveCaseInsensitive(JsonObject obj, string key)
    {
        foreach (var existing in obj.Select(static kv => kv.Key).ToArray())
        {
            if (string.Equals(existing, key, StringComparison.OrdinalIgnoreCase))
            {
                obj.Remove(existing);
            }
        }
    }

    private static MemberBinding? FindBinding(string name)
        => Members.FirstOrDefault(m =>
            string.Equals(m.ClrName, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.WireName, name, StringComparison.OrdinalIgnoreCase));

    private static ConstructorInfo? ResolvePrimaryConstructor()
        => typeof(TCommand).GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(static c =>
            {
                var parameters = c.GetParameters();
                return !(parameters.Length == 1 && parameters[0].ParameterType == typeof(TCommand));
            })
            .OrderByDescending(static c => c.GetParameters().Length)
            .FirstOrDefault();

    private static IReadOnlyList<MemberBinding> BuildMemberBindings()
    {
        var bindings = new List<MemberBinding>();
        var ctorParams = PrimaryConstructor?.GetParameters() ?? [];

        foreach (var prop in typeof(TCommand).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length != 0)
            {
                continue;
            }

            var matchingParam = ctorParams.FirstOrDefault(p =>
                string.Equals(p.Name, prop.Name, StringComparison.OrdinalIgnoreCase));
            var wireName = matchingParam?.GetCustomAttributes(true).OfType<IModelNameProvider>().FirstOrDefault(n => !string.IsNullOrEmpty(n.Name))?.Name
                ?? prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                ?? ToCamelCase(prop.Name);

            bindings.Add(new MemberBinding(prop.Name, wireName, prop.PropertyType, prop, matchingParam));
        }

        foreach (var param in ctorParams)
        {
            if (string.IsNullOrWhiteSpace(param.Name))
            {
                continue;
            }

            if (bindings.Any(b => string.Equals(b.ClrName, param.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var wireName = param.GetCustomAttributes(true).OfType<IModelNameProvider>().FirstOrDefault(n => !string.IsNullOrEmpty(n.Name))?.Name
                ?? ToCamelCase(param.Name);
            bindings.Add(new MemberBinding(param.Name, wireName, param.ParameterType, null, param));
        }

        return bindings;
    }

    private static string ToCamelCase(string name)
        => string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private sealed record MemberBinding(
        string ClrName,
        string WireName,
        Type MemberType,
        PropertyInfo? Property,
        ParameterInfo? Parameter);
}
