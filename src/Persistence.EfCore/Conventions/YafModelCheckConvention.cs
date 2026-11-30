using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Migrations;

namespace YAF.Persistence.EfCore.Conventions;

/// <summary>
/// Fails the model of a YAF context when <c>ApplyYafModel</c> was not called or a <see langword="string"/> property, also one inside a
/// complex type, has no maximum length (05 §2). It runs last among the finalizing conventions, so the provider's own lengths are already set.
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
    }

    // The properties declared on a type and, recursively, on its complex properties' types.
    private static IEnumerable<IConventionProperty> Properties(IConventionTypeBase type)
        => type.GetDeclaredProperties()
            .Concat(type.GetDeclaredComplexProperties().SelectMany(complexProperty => Properties(complexProperty.ComplexType)));
}
