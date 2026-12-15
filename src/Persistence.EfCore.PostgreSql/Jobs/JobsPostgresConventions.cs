using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using YAF.Persistence.EfCore.Jobs;

namespace YAF.Persistence.EfCore.PostgreSql.Jobs;

/// <summary>
/// Makes the unique index of <c>yaf_jobs</c> on <c>tenant_id</c>, <c>name</c> and <c>dedup_key</c> treat nulls as equal (07 §1; plan 0032,
/// research §2): two open jobs without a tenant and with one key conflict, as two of one tenant do. An app's migration gets
/// <c>NULLS NOT DISTINCT</c> from the model. A model without <see cref="JobRow"/> is left alone.
/// </summary>
internal sealed class JobsPostgresConventions : IModelFinalizingConvention
{
    private static readonly string[] s_deduplicationKey = [nameof(JobRow.Tenant), nameof(JobRow.Name), nameof(JobRow.DeduplicationKey)];

    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        if (modelBuilder.Metadata.FindEntityType(typeof(JobRow)) is not { } jobs)
        {
            return;
        }

        jobs.GetIndexes().SingleOrDefault(index => index.Properties.Select(property => property.Name).SequenceEqual(s_deduplicationKey))
            ?.Builder.AreNullsDistinct(false);
    }
}
