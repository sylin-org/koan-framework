using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Lifecycle;

namespace Koan.Data.Core.Model;

internal sealed class EntityValidationPlan
{
    private readonly Func<object, object?>[] _getters;
    private readonly PropertyValidationRule[] _rules;
    private readonly IReadOnlyDictionary<string, string> _wireFields;
    private readonly bool _isValidatedEntity;
    private readonly bool _isValidatableObject;

    private sealed record PropertyValidationRule(
        int GetterIndex,
        string PropertyName,
        string WireField,
        bool IsId,
        ValidationAttribute[] Attributes);

    private EntityValidationPlan(
        Func<object, object?>[] getters,
        PropertyValidationRule[] rules,
        IReadOnlyDictionary<string, string> wireFields,
        bool isValidatedEntity,
        bool isValidatableObject)
    {
        _getters = getters;
        _rules = rules;
        _wireFields = wireFields;
        _isValidatedEntity = isValidatedEntity;
        _isValidatableObject = isValidatableObject;
    }

    public bool HasValidation => _rules.Length > 0 || _isValidatedEntity || _isValidatableObject;

    public static EntityValidationPlan Compile(
        Type entityType,
        string idPropertyName,
        Func<Type, PropertyInfo, Func<object, object?>> compileGetter)
    {
        var getters = new List<Func<object, object?>>();
        var rules = new List<PropertyValidationRule>();
        var wireFields = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var prop in entityType.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0)
                continue;

            var wireField = prop.GetCustomAttribute<JsonPropertyNameAttribute>(inherit: true)?.Name
                ?? JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
            wireFields[prop.Name] = wireField;

            var isId = string.Equals(prop.Name, idPropertyName, StringComparison.Ordinal)
                || prop.IsDefined(typeof(IdentifierAttribute), inherit: true);

            if (isId)
            {
                var dbGen = prop.GetCustomAttribute<DatabaseGeneratedAttribute>(inherit: true);
                if (dbGen is { DatabaseGeneratedOption: DatabaseGeneratedOption.Identity or DatabaseGeneratedOption.Computed })
                    continue;
            }

            var attrs = new List<ValidationAttribute>();
            foreach (var attr in prop.GetCustomAttributes(inherit: true))
            {
                if (attr is ValidationAttribute validationAttr)
                {
                    attrs.Add(validationAttr);
                }
            }

            if (attrs.Count == 0)
                continue;

            attrs.Sort(static (left, right) => Priority(left).CompareTo(Priority(right)));

            var getterIndex = getters.Count;
            getters.Add(compileGetter(entityType, prop));
            rules.Add(new PropertyValidationRule(getterIndex, prop.Name, wireField, isId, attrs.ToArray()));
        }

        return new EntityValidationPlan(
            getters.ToArray(),
            rules.ToArray(),
            wireFields,
            typeof(IValidatedEntity).IsAssignableFrom(entityType),
            typeof(IValidatableObject).IsAssignableFrom(entityType));

        static int Priority(ValidationAttribute attr) => attr is RequiredAttribute ? 0 : 1;
    }

    public void Validate(
        object entity,
        bool skipIdRules = false,
        IReadOnlyList<EntityLifecycleRule>? lifecycleRules = null)
    {
        if (!HasValidation && lifecycleRules is not { Count: > 0 }) return;

        Dictionary<string, List<string>>? errors = null;
        ValidationContext? validationContext = null;

        for (var i = 0; i < _rules.Length; i++)
        {
            var rule = _rules[i];
            if (skipIdRules && rule.IsId) continue;

            var value = _getters[rule.GetterIndex](entity);
            validationContext ??= new ValidationContext(entity);
            validationContext.MemberName = rule.PropertyName;
            validationContext.DisplayName = rule.PropertyName;

            for (var j = 0; j < rule.Attributes.Length; j++)
            {
                var attr = rule.Attributes[j];
                var result = attr.GetValidationResult(value, validationContext);
                if (result is null || result == ValidationResult.Success) continue;

                var message = result.ErrorMessage ?? attr.FormatErrorMessage(rule.PropertyName);
                var recorded = false;
                foreach (var memberName in result.MemberNames)
                {
                    if (string.IsNullOrWhiteSpace(memberName)) continue;
                    var targetField = string.Equals(memberName, rule.PropertyName, StringComparison.Ordinal)
                        ? rule.WireField
                        : ResolveWireField(memberName);
                    AddError(ref errors, targetField, message);
                    recorded = true;
                }
                if (!recorded)
                {
                    AddError(ref errors, rule.WireField, message);
                }

                if (attr is RequiredAttribute) break;
            }
        }

        if (_isValidatableObject && entity is IValidatableObject validatable)
        {
            var objectContext = new ValidationContext(entity);
            foreach (var result in validatable.Validate(objectContext))
            {
                if (result is null || result == ValidationResult.Success) continue;
                var message = string.IsNullOrWhiteSpace(result.ErrorMessage) ? "Validation failed." : result.ErrorMessage;
                var recorded = false;
                foreach (var memberName in result.MemberNames)
                {
                    if (string.IsNullOrWhiteSpace(memberName)) continue;
                    AddError(ref errors, ResolveWireField(memberName), message);
                    recorded = true;
                }
                if (!recorded)
                {
                    AddError(ref errors, "", message);
                }
            }
        }

        if (_isValidatedEntity && entity is IValidatedEntity validated)
        {
            try
            {
                validated.Validate();
            }
            catch (ValidationException vex)
            {
                var recorded = false;
                foreach (var memberName in vex.ValidationResult.MemberNames)
                {
                    if (string.IsNullOrWhiteSpace(memberName)) continue;
                    AddError(ref errors, ResolveWireField(memberName), vex.Message);
                    recorded = true;
                }
                if (!recorded)
                {
                    AddError(ref errors, "", vex.Message);
                }
            }
            catch (Refusal refusal) when (refusal.Reason.Kind == ReasonKind.Invalid)
            {
                if (refusal.Reason.Errors is { Count: > 0 } reasonErrors)
                {
                    foreach (var (field, messages) in reasonErrors)
                    {
                        foreach (var message in messages)
                            AddError(ref errors, field, message);
                    }
                }
                else
                {
                    AddError(ref errors, refusal.Reason.Field ?? "", refusal.Reason.Text);
                }
            }
        }

        if (lifecycleRules is { Count: > 0 })
        {
            for (var i = 0; i < lifecycleRules.Count; i++)
            {
                var rule = lifecycleRules[i];
                if (!rule.Predicate(entity))
                {
                    AddError(ref errors, rule.Field ?? "", rule.Message);
                }
            }
        }

        if (errors is null || errors.Count == 0) return;

        if (errors.Count == 1)
        {
            foreach (var (field, messages) in errors)
            {
                if (messages.Count == 1)
                {
                    var singleReason = string.IsNullOrEmpty(field)
                        ? Reason.Invalid(messages[0])
                        : Reason.Invalid(field, messages[0]);
                    throw new Refusal(singleReason);
                }
            }
        }

        var map = new Dictionary<string, string[]>(errors.Count, StringComparer.Ordinal);
        foreach (var (field, messages) in errors)
            map[field] = messages.ToArray();
        throw new Refusal(Reason.Invalid(map));
    }

    private string ResolveWireField(string memberName)
    {
        if (_wireFields.TryGetValue(memberName, out var wire))
            return wire;
        if (!memberName.Contains('.', StringComparison.Ordinal))
            return JsonNamingPolicy.CamelCase.ConvertName(memberName);
        return string.Join('.', memberName.Split('.').Select(static segment =>
            segment.Length == 0 ? segment : JsonNamingPolicy.CamelCase.ConvertName(segment)));
    }

    private static void AddError(ref Dictionary<string, List<string>>? errors, string field, string message)
    {
        errors ??= new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!errors.TryGetValue(field, out var list))
        {
            list = new List<string>(1);
            errors[field] = list;
        }
        list.Add(message);
    }
}
