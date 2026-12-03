using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Conventions;

/// <summary>
/// Fails the model of a YAF context when <c>ApplyYafModel</c> was not called, a <see langword="string"/> property, also one inside a
/// complex type, has no maximum length (05 §2), or an entity type has no tenant (05 §4): it is not <see cref="ITenantOwnedMemento"/>, not a
/// child of a tenant-owned entity type and not marked <see cref="SharedAcrossTenantsAttribute"/>. A child is an owned type, or an entity type
/// with a required foreign key, whose owner or principal is tenant-owned or itself such a child. A derived entity type belongs to the
/// hierarchy of its root. It runs last among the finalizing conventions, so the provider's own lengths are already set.
/// It leaves alone a model whose only entity type is <see cref="HistoryRow"/>: EF Core builds that model for its migration history table with
/// the context's conventions but without its <c>OnModelCreating</c>, and it holds nothing of the app's.
/// </summary>
internal sealed class YafModelCheckConvention : IModelFinalizingConvention
{
    /// <summary>The model annotation <c>ApplyYafModel</c> records; the check removes it, so it never reaches a migration.</summary>
    internal const string AppliedAnnotation = "Yaf:ModelApplied";

    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        var model = modelBuilder.Metadata;
        if (model.GetEntityTypes().ToList() is [var only] && only.ClrType == typeof(HistoryRow))
        {
            return;
        }

        if (model.FindAnnotation(AppliedAnnotation) is null)
        {
            throw new InvalidOperationException("The model does not apply YAF's model: call modelBuilder.ApplyYafModel(this) last in OnModelCreating.");
        }

        model.RemoveAnnotation(AppliedAnnotation);
        var unbounded = model.GetEntityTypes().SelectMany(Properties)
            .FirstOrDefault(property => property.ClrType == typeof(string) && property.GetMaxLength() is null);
        if (unbounded is not null)
        {
            throw new InvalidOperationException(
                $"The string property '{unbounded.DeclaringType.DisplayName()}.{unbounded.Name}' has no maximum length: set one with HasMaxLength.");
        }

        var tenantless = model.GetEntityTypes().FirstOrDefault(entityType => !IsShared(entityType) && !IsTenantOwned(entityType, []));
        if (tenantless is not null)
        {
            throw new InvalidOperationException(
                $"The entity type '{tenantless.DisplayName()}' has no tenant: implement {nameof(ITenantOwnedMemento)}, map it as a child of a "
                + $"tenant-owned entity type, or mark its class [{nameof(SharedAcrossTenantsAttribute)}(\"reason\")].");
        }
    }

    // Whether the class of the entity type's root is marked shared. The marker covers that type alone, never its owned types or dependents.
    private static bool IsShared(IConventionEntityType entityType)
        => entityType.GetRootType().ClrType.IsDefined(typeof(SharedAcrossTenantsAttribute), inherit: false);

    // Whether the rows of the entity type belong to a tenant, through the type itself or a tenant-owned owner or principal. The visited set
    // ends a cycle of foreign keys.
    private static bool IsTenantOwned(IConventionEntityType entityType, HashSet<IConventionEntityType> visited)
    {
        var root = entityType.GetRootType();
        if (!visited.Add(root))
        {
            return false;
        }

        return typeof(ITenantOwnedMemento).IsAssignableFrom(root.ClrType)
            || root.GetForeignKeys()
                .Where(foreignKey => foreignKey.IsOwnership || foreignKey.IsRequired)
                .Any(foreignKey => IsTenantOwned(foreignKey.PrincipalEntityType, visited));
    }

    // The properties declared on a type and, recursively, on its complex properties' types.
    private static IEnumerable<IConventionProperty> Properties(IConventionTypeBase type)
        => type.GetDeclaredProperties()
            .Concat(type.GetDeclaredComplexProperties().SelectMany(complexProperty => Properties(complexProperty.ComplexType)));
}
