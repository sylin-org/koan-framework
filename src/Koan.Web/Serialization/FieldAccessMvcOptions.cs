using System.Runtime.CompilerServices;
using System.Text.Json;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Web.Serialization;

/// <summary>Retains MVC's System.Text.Json formatters, substituting per-operation guarded options when required.</summary>
internal sealed class FieldAccessMvcOptions(IOptions<JsonOptions> json, ILoggerFactory logs) : IPostConfigureOptions<MvcOptions>
{
    public void PostConfigure(string? name, MvcOptions options)
    {
        for (var i = 0; i < options.InputFormatters.Count; i++)
            if (options.InputFormatters[i] is SystemTextJsonInputFormatter input)
                options.InputFormatters[i] = new Input(input, json.Value, logs);
    }

    private sealed class Input(IInputFormatter original, JsonOptions json, ILoggerFactory logs) : IInputFormatter
    {
        private static readonly ConditionalWeakTable<JsonSerializerOptions, SystemTextJsonInputFormatter> Formatters = new();

        public bool CanRead(InputFormatterContext context) => original.CanRead(context);

        public async Task<InputFormatterResult> ReadAsync(InputFormatterContext context)
        {
            var effective = context.HttpContext.RequestServices.GetRequiredService<EntityRequestContextBuilder>()
                .Build(new QueryOptions(), context.HttpContext.RequestAborted, context.HttpContext);
            var access = await FieldAccess.Prepare(context.ModelType, context.HttpContext.RequestServices,
                effective.User, context.HttpContext.RequestAborted).ConfigureAwait(false);
            // SEC-0044: an intake body only creates, so a server-owned member it names is refused while it is bound.
            if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IntakeAttribute>() is { } intake)
                access.AsIntake(intake.ServerAssignsIdentity);
            // A body that binds a server-owned member takes the guarded contract on the standard formatter, which records
            // which server-owned members the wire document named (SEC-0044).
            var tracksWire = access.BindsServerOwned
                && original.GetType() == typeof(SystemTextJsonInputFormatter)
                && FieldAccess.UsesStandardResolver(json.JsonSerializerOptions.TypeInfoResolver);
            if (!access.RequiresGuardedSerialization && !tracksWire)
                return await original.ReadAsync(context).ConfigureAwait(false);

            try
            {
                var descriptor = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
                var controllerType = descriptor?.ControllerTypeInfo.AsType();
                var operation = descriptor is not null && controllerType is not null
                    ? EntityOperation.Of(descriptor.MethodInfo, controllerType)
                    : null;

                if (operation is { Declared: true, Writes: { } declaredWrites }
                    && EntityOperation.EntityOf(controllerType!) == context.ModelType)
                {
                    foreach (var member in declaredWrites)
                    {
                        access.DemandWritePath(member.Name);
                    }
                }
                else
                {
                    // A typed body is a complete value, including constructor-bound and omitted properties.
                    access.DemandReplacement();
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                context.ModelState.TryAddModelError(context.ModelName, ex.Message);
                return await InputFormatterResult.FailureAsync().ConfigureAwait(false);
            }

            var guardedOptions = access.CreateSerializerOptions(json.JsonSerializerOptions);
            var formatter = Formatters.GetValue(guardedOptions, opts =>
            {
                var copy = new JsonOptions
                {
                    AllowInputFormatterExceptionMessages = json.AllowInputFormatterExceptionMessages
                };
                FieldAccess.CopyOptions(opts, copy.JsonSerializerOptions);
                return new SystemTextJsonInputFormatter(copy, logs.CreateLogger<SystemTextJsonInputFormatter>());
            });
            return await formatter.ReadAsync(context).ConfigureAwait(false);
        }
    }
}
