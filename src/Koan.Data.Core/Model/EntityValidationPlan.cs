using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Core.Commands;

namespace Koan.Data.Core.Model;

internal sealed class EntityValidationPlan
{
    private readonly Func<object, object?>[] _getters;
    private readonly PropertyValidationRule[] _rules;
    private readonly bool _isValidatedEntity;

    private sealed record PropertyValidationRule(
        int GetterIndex,
        string PropertyName,
        string WireField,
        bool IsId,
        ValidationAttribute[] Attributes);

    private EntityValidationPlan(
        Func<object, object?>[] getters,
        PropertyValidationRule[] rules,
        bool isValidatedEntity)
    {
        _getters = getters;
        _rules = rules;
        _isValidatedEntity = isValidatedEntity;
    }

    public bool HasValidation => _rules.Length > 0 || _isValidatedEntity;

    public static EntityValidationPlan Compile(
        Type entityType,
        string idPropertyName,
        Func<Type, PropertyInfo, Func<object, object?>> compileGetter)
    {
        var getters = new List<Func<object, object?>>();
        var rules = new List<PropertyValidationRule>();

        foreach (var prop in entityType.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0)
                continue;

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
                if (attr is RequiredAttribute or MaxLengthAttribute or StringLengthAttribute or RangeAttribute)
                {
                    attrs.Add((ValidationAttribute)attr);
                }
            }

            if (attrs.Count == 0)
                continue;

            attrs.Sort(static (left, right) => Priority(left).CompareTo(Priority(right)));

            var getterIndex = getters.Count;
            getters.Add(compileGetter(entityType, prop));
            var wireField = prop.GetCustomAttribute<JsonPropertyNameAttribute>(inherit: true)?.Name
                ?? JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
            rules.Add(new PropertyValidationRule(getterIndex, prop.Name, wireField, isId, attrs.ToArray()));
        }

        return new EntityValidationPlan(
            getters.ToArray(),
            rules.ToArray(),
            typeof(IValidatedEntity).IsAssignableFrom(entityType));

        static int Priority(ValidationAttribute attr) => attr is RequiredAttribute ? 0 : 1;
    }

    public void Validate(object entity, bool skipIdRules = false)
    {
        if (!HasValidation) return;

        for (var i = 0; i < _rules.Length; i++)
        {
            var rule = _rules[i];
            if (skipIdRules && rule.IsId) continue;

            var value = _getters[rule.GetterIndex](entity);
            for (var j = 0; j < rule.Attributes.Length; j++)
            {
                var attr = rule.Attributes[j];
                if (!attr.IsValid(value))
                {
                    throw new Refusal(Reason.Invalid(rule.WireField, attr.FormatErrorMessage(rule.PropertyName)));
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
                var member = vex.ValidationResult.MemberNames.FirstOrDefault();
                var reason = string.IsNullOrWhiteSpace(member)
                    ? Reason.Invalid(vex.Message)
                    : Reason.Invalid(JsonNamingPolicy.CamelCase.ConvertName(member), vex.Message);
                throw new Refusal(reason);
            }
        }
    }
}
