using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Scope;

namespace Koan.Data.Core;

internal sealed partial class EntityInterceptorPipeline<TEntity, TKey>
{
    // --- field-transform helpers (ARCH-0098 §0). All are no-op fast paths when the type has no transform. ---

    private static FieldTransformContext TransformContextFor(DataOperationContext scope)
        => scope.Bound.Bindings.IsDefaultOrEmpty
            ? FieldTransformContext.Empty
            : new FieldTransformContext(scope.Bound.Bindings);

    private StorageWritePlan WritePlanFor(TEntity entity)
        => !_isEntityFamily || entity.GetType() == typeof(TEntity)
            ? _writePlan
            : StorageWritePlan.For(entity.GetType(), _services);

    private void ValidateModel(TEntity entity)
    {
        if (Transfers.TransferFidelityScope.IsExact) return;
        var descriptor = _isEntityFamily && entity.GetType() != typeof(TEntity)
            ? EntityDescriptor.For(entity.GetType())
            : EntityDescriptor.For<TEntity>();
        // DATA-0183 trap 5: a key the store generates on this route (probed once in GuardCore) is exempt as well.
        var skipIdRules = _isProviderGeneratedId || Volatile.Read(ref _storeGeneratedId) == StoreGeneratedIdYes;
        descriptor.ValidationPlan.Validate(entity, skipIdRules: skipIdRules, Lifecycle?.Rules);
    }

    private EntityMember? VersionTokenFor(TEntity entity)
        => Transfers.TransferFidelityScope.IsExact
            ? null
            : (_isEntityFamily && entity.GetType() != typeof(TEntity)
                ? EntityDescriptor.For(entity.GetType()).Version
                : EntityDescriptor.For<TEntity>().Version);

    private bool StreamsChangesFor(TEntity? entity)
        => entity is not null && _isEntityFamily && entity.GetType() != typeof(TEntity)
            ? EntityDescriptor.For(entity.GetType()).StreamsChanges
            : _streamsChanges;

    private ValueTask NotifyChanged(
        EntityChangeKind kind,
        object key,
        TEntity? entity,
        DataOperationContext scope,
        CancellationToken ct)
    {
        if (_changeSinks.Length == 0 || Transfers.TransferFidelityScope.IsExact || !StreamsChangesFor(entity))
            return ValueTask.CompletedTask;

        var entityType = entity?.GetType() ?? typeof(TEntity);
        var change = new EntityChange(entityType, key, entity, kind, scope.Bound.Bindings);
        if (scope.Uncommitted is { } uncommitted)
        {
            uncommitted.AfterCommit(token => DispatchChange(change, token));
            return ValueTask.CompletedTask;
        }

        return new ValueTask(DispatchChange(change, ct));
    }

    private async Task DispatchChange(EntityChange change, CancellationToken ct)
    {
        for (var i = 0; i < _changeSinks.Length; i++)
        {
            await _changeSinks[i].OnChanged(change, ct).ConfigureAwait(false);
        }
    }

    private StorageFieldTransformPlan.Compiled FieldTransformFor(TEntity entity)
        => !_isEntityFamily || entity.GetType() == typeof(TEntity)
            ? _fieldTransform
            : _fieldTransforms.For(entity.GetType());

    /// <summary>The persist payload for a write: a transformed clone when a transform exists, else the entity itself.</summary>
    private TEntity WritePayload(TEntity entity, in FieldTransformContext context)
    {
        var transform = FieldTransformFor(entity);
        return transform.HasTransforms ? (TEntity)transform.CloneForWrite(entity, in context) : entity;
    }

    private void PropagateGeneratedIdentity(TEntity original, TEntity persisted)
    {
        if (ReferenceEquals(original, persisted)) return;
        var id = persisted.Id;
        if (EqualityComparer<TKey>.Default.Equals(original.Id, id) ||
            EqualityComparer<TKey>.Default.Equals(id, default!))
            return;

        SetEntityIdentity(original, id);
    }

    private void SetEntityIdentity(TEntity entity, TKey id)
    {
        var identity = _isEntityFamily && entity.GetType() != typeof(TEntity)
            ? EntityDescriptor.For(entity.GetType()).Identity
            : EntityDescriptor.For<TEntity>().Identity;
        if (identity.CanWrite) identity.Set(entity, id);
    }

    /// <summary>Restore plaintext on a single returned entity, in place.</summary>
    private TEntity? Reverse(TEntity? entity, in FieldTransformContext context)
    {
        if (entity is not null)
        {
            var transform = FieldTransformFor(entity);
            if (transform.HasTransforms) transform.ApplyOnRead(entity, in context);
        }
        return entity;
    }

    /// <summary>Restore plaintext on every entity in a query result, in place.</summary>
    private RepositoryQueryResult<TEntity> Reverse(RepositoryQueryResult<TEntity> result, in FieldTransformContext context)
    {
        if (_fieldTransform.HasTransforms || _isEntityFamily)
            for (var i = 0; i < result.Items.Count; i++)
            {
                var e = result.Items[i];
                if (e is null) continue;
                var transform = FieldTransformFor(e);
                if (transform.HasTransforms) transform.ApplyOnRead(e, in context);
            }
        return result;
    }

    /// <summary>Restore plaintext on every non-null entity in a get-many result, in place.</summary>
    private IReadOnlyList<TEntity?> Reverse(IReadOnlyList<TEntity?> items, in FieldTransformContext context)
    {
        if (_fieldTransform.HasTransforms || _isEntityFamily)
            for (var i = 0; i < items.Count; i++)
            {
                var e = items[i];
                if (e is null) continue;
                var transform = FieldTransformFor(e);
                if (transform.HasTransforms) transform.ApplyOnRead(e, in context);
            }
        return items;
    }

    /// <summary>Restore plaintext on every entity in a bounded read result, in place.</summary>
    private void ReverseItems(IReadOnlyList<TEntity> items, in FieldTransformContext context)
    {
        if (!_fieldTransform.HasTransforms && !_isEntityFamily) return;
        for (var i = 0; i < items.Count; i++)
        {
            var entity = items[i];
            var transform = FieldTransformFor(entity);
            if (transform.HasTransforms) transform.ApplyOnRead(entity, in context);
        }
    }

    private bool AnyFieldTransforms(IList<TEntity> entities)
    {
        if (!_isEntityFamily) return _fieldTransform.HasTransforms;
        for (var i = 0; i < entities.Count; i++)
            if (FieldTransformFor(entities[i]).HasTransforms) return true;
        return false;
    }
}
