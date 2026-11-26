using Koan.Classification.Crypto;
using Koan.Classification.Infrastructure;
using Koan.Core.Scope;
using Koan.Data.Abstractions.Pipeline;

namespace Koan.Classification.Pipeline;

/// <summary>Builds the Classification transform once for each applicable Entity type in the current host.</summary>
internal sealed class ClassificationFieldTransformContributor(
    IFieldCipher cipher,
    IClassificationKeyProvider keys,
    ScopePlan scope) : IFieldTransformContributor
{
    public string Id => Constants.Pipeline.ContributorId;

    public int Order => Constants.Pipeline.Order;

    public IFieldTransform? Build(Type entityType)
    {
        var bag = new ClassifiedPropertyBag(entityType);
        return bag.HasClassifiedFields
            ? new ClassificationFieldTransform(entityType, cipher, keys, scope.For(entityType), bag)
            : null;
    }
}
