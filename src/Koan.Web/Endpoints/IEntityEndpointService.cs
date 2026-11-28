using System.Threading.Tasks;

namespace Koan.Web.Endpoints;

public interface IEntityEndpointService<TEntity>
    where TEntity : class
{
    Task<EntityCollectionResult<TEntity>> GetCollection(EntityCollectionRequest request);
    Task<EntityCollectionResult<TEntity>> Query(EntityQueryRequest request);
    Task<EntityModelResult<TEntity>> GetNew(EntityGetNewRequest request);
    Task<EntityModelResult<TEntity>> GetById(EntityGetByIdRequest request);
    Task<EntityModelResult<TEntity>> Upsert(EntityUpsertRequest<TEntity> request);
    Task<EntityEndpointResult> UpsertMany(EntityUpsertManyRequest<TEntity> request);
    Task<EntityModelResult<TEntity>> Delete(EntityDeleteRequest request);
    Task<EntityEndpointResult> DeleteMany(EntityDeleteManyRequest request);
    Task<EntityEndpointResult> DeleteByQuery(EntityDeleteByQueryRequest request);
    Task<EntityEndpointResult> DeleteAll(EntityDeleteAllRequest request);
    Task<EntityModelResult<TEntity>> Patch(EntityPatchRequest<TEntity> request);
    Task<EntityModelResult<TEntity>> Transition(EntityTransitionRequest<TEntity> request);
}
