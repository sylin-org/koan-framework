using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Querying;

internal readonly record struct ProjectionAnalysisResult(
    IReadOnlyList<FieldPath> Paths,
    bool FullEntityRequired);

internal static class ProjectionExpressionAnalyzer
{
    public static ProjectionAnalysisResult Analyze<TEntity, TResult>(Expression<Func<TEntity, TResult>> selector)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(selector);

        var analysis = AnalyzeUntyped(typeof(TEntity), selector);
        ValidateReadPolicies(typeof(TEntity), analysis.Paths);
        EntityMetadataProvider.FieldAccessEvaluator?.DemandReadPaths(typeof(TEntity), analysis.Paths);
        return analysis;
    }

    public static ProjectionAnalysisResult AnalyzeUntyped(Type entityType, LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(selector);

        if (selector.Parameters.Count == 0)
            return new ProjectionAnalysisResult(Array.Empty<FieldPath>(), FullEntityRequired: false);

        var visitor = new PathExtractionVisitor(entityType, selector.Parameters[0]);
        visitor.Visit(selector.Body);
        return new ProjectionAnalysisResult(visitor.Paths, visitor.FullEntityRequired);
    }

    public static bool TryExtractSingleFieldPath<TEntity, TResult>(
        Expression<Func<TEntity, TResult>> selector,
        out FieldPath fieldPath)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(selector);

        fieldPath = null!;
        var current = selector.Body;
        while (current is UnaryExpression unary &&
               unary.NodeType is ExpressionType.Convert or ExpressionType.ConvertChecked)
        {
            current = unary.Operand;
        }

        if (current is not MemberExpression memberExpr)
            return false;

        var segments = new List<string>();
        Expression? cursor = memberExpr;
        while (cursor is MemberExpression m)
        {
            segments.Insert(0, m.Member.Name);
            cursor = m.Expression;
            while (cursor is UnaryExpression u &&
                   u.NodeType is ExpressionType.Convert or ExpressionType.ConvertChecked)
            {
                cursor = u.Operand;
            }
        }

        if (!ReferenceEquals(cursor, selector.Parameters[0]) || segments.Count == 0)
            return false;

        var candidate = FieldPath.Of(segments.ToArray());
        ValidateFieldPolicy(typeof(TEntity), candidate);
        try
        {
            var resolved = FieldPathResolver.Resolve(typeof(TEntity), candidate);
            if (resolved.Members.Count == 0) return false;
            fieldPath = resolved.CanonicalPath ?? candidate;
            return true;
        }
        catch (InvalidFilterFieldException)
        {
            return false;
        }
    }

    public static void ValidateReadPolicies(Type entityType, IReadOnlyList<FieldPath> paths)
    {
        for (var i = 0; i < paths.Count; i++)
        {
            ValidateFieldPolicy(entityType, paths[i]);
        }
    }

    public static void ValidateFieldPolicy(Type entityType, FieldPath path)
    {
        var current = entityType;
        for (var i = 0; i < path.Segments.Count; i++)
        {
            var segment = path.Segments[i];
            var element = FieldPathResolver.TryGetElementType(current);
            if (element is not null && i > 0)
                current = element;

            var prop = current.GetProperty(segment, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            if (prop is null && element is not null)
            {
                prop = element.GetProperty(segment, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
                if (prop is not null) current = element;
            }

            if (prop is null) break;

            var policy = FieldPolicy.Resolve(prop);
            if (policy.Wire == WirePolicy.WriteOnly)
            {
                throw new InvalidOperationException(
                    $"Property '{entityType.Name}.{prop.Name}' is marked write-only ([Secret]) and cannot be projected or aggregated.");
            }

            current = prop.PropertyType;
        }
    }

    private sealed class PathExtractionVisitor(Type entityType, ParameterExpression rootParam) : ExpressionVisitor
    {
        private readonly string? _idPropertyName = Model.EntityDescriptor.TryFor(entityType, out var descriptor) ? descriptor.Identity.Name : null;
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly List<FieldPath> _paths = new();

        public bool FullEntityRequired { get; private set; }
        public IReadOnlyList<FieldPath> Paths => _paths.Count == 0 ? Array.Empty<FieldPath>() : _paths;

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (ReferenceEquals(node, rootParam))
                FullEntityRequired = true;
            return node;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var chain = new List<MemberExpression>();
            Expression? cursor = node;
            while (cursor is MemberExpression m)
            {
                chain.Insert(0, m);
                cursor = m.Expression;
                while (cursor is UnaryExpression u &&
                       u.NodeType is ExpressionType.Convert or ExpressionType.ConvertChecked)
                {
                    cursor = u.Operand;
                }
            }

            if (!ReferenceEquals(cursor, rootParam) || chain.Count == 0)
            {
                return base.VisitMember(node);
            }

            var rootMember = chain[0].Member;
            var segments = new List<string>(chain.Count);
            var currentType = entityType;

            for (var i = 0; i < chain.Count; i++)
            {
                var member = chain[i].Member;
                var memberType = member switch
                {
                    PropertyInfo p => p.PropertyType,
                    FieldInfo f => f.FieldType,
                    _ => typeof(object)
                };

                if (i > 0)
                {
                    var prop = currentType.GetProperty(member.Name, BindingFlags.Instance | BindingFlags.Public);
                    if (prop is null) break;
                }

                segments.Add(member.Name);

                var unwrapped = Nullable.GetUnderlyingType(memberType) ?? memberType;
                if (TypeClassification.IsSimple(unwrapped) ||
                    memberType == typeof(string) ||
                    memberType == typeof(byte[]) ||
                    FieldPathResolver.TryGetElementType(memberType) is not null)
                {
                    break;
                }

                currentType = unwrapped;
            }

            if (segments.Count > 0)
            {
                var path = FieldPath.Of(segments.ToArray());
                if (_seen.Add(path.ToString()))
                {
                    _paths.Add(path);
                }
            }

            if (rootMember is PropertyInfo rootProp)
            {
                var isExcluded = rootProp.IsDefined(typeof(NotMappedAttribute), inherit: true) ||
                                 rootProp.IsDefined(typeof(IgnoreStorageAttribute), inherit: true);
                var isComputedReadOnly = rootProp.GetSetMethod(nonPublic: true) is null &&
                                         !string.Equals(rootProp.Name, _idPropertyName, StringComparison.Ordinal);
                if (isExcluded || isComputedReadOnly)
                {
                    FullEntityRequired = true;
                }
            }

            return node;
        }
    }
}
