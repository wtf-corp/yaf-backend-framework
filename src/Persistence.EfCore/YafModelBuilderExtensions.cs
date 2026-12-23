using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Conventions;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Processes;
using YAF.Persistence.EfCore.Protection;
using YAF.Persistence.EfCore.Tenancy;
using YAF.Persistence.EfCore.Workers;

namespace YAF.Persistence.EfCore;

/// <summary>Applies YAF's part of the model of a <see cref="YafDbContext"/>.</summary>
public static class YafModelBuilderExtensions
{
    /// <summary>
    /// Applies YAF's model to <paramref name="modelBuilder"/>. Call it last in <see cref="DbContext.OnModelCreating"/>, after the
    /// service's own configuration.
    /// </summary>
    /// <param name="modelBuilder">The builder of the context's model.</param>
    /// <param name="context">The context whose model is built.</param>
    /// <remarks>
    /// It maps every <c>Money</c>, <c>Period</c> and <c>DateRange</c> member of the model's entity types as a complex property, one
    /// column per component (<c>Price_Amount</c>, <c>Price_Currency</c>); a nullable member gets nullable columns. Without this call the
    /// model fails to build with an <see cref="InvalidOperationException"/>.
    /// <para>
    /// It adds the named query filter <c>tenant</c> to every entity type that implements <c>ITenantOwnedMemento</c>: a query returns the rows
    /// of the execution context's tenant and of its additional tenants, or every row inside a cross-tenant elevation, and none when the context
    /// has no tenant or there is no context. It adds <c>softDelete</c> to every entity type that implements <c>ISoftDeletableMemento</c>: a
    /// query returns the rows whose <c>DeletedAt</c> is not set. Both apply to the root of a hierarchy.
    /// </para>
    /// <para>
    /// It gives every entity type that implements <c>IOwnedEntityMemento</c>, a child of an aggregate, the shadow property <c>TenantId</c>
    /// (column <c>tenant_id</c> under the PostgreSQL naming convention) and the <c>tenant</c> filter on it; an owned child is filtered through its
    /// owner. Persistence fills it with the execution context's tenant when the row is added. The child's data class has no such member, so
    /// add the column to the table in a migration.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="ISubjectKeysDbContext"/> it maps <see cref="SubjectKeyRow"/> to the table
    /// <c>yaf_subject_keys</c>, a tenant-owned table with the <c>tenant</c> filter; for another context it maps no such table.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IAuditDbContext"/> it maps <see cref="AuditRow"/>, <see cref="AuditSealRow"/>,
    /// <see cref="AuditCheckpointRow"/> and <see cref="AuditAnchorRow"/> to the tables <c>yaf_audit</c> (key <c>id</c> and <c>occurred_at</c>),
    /// <c>yaf_audit_seals</c> (key <c>audit_id</c> and <c>occurred_at</c>), <c>yaf_audit_checkpoints</c> and <c>yaf_audit_anchor</c>, each
    /// tenant-owned with the <c>tenant</c> filter; for another context it maps none of them.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IBusinessEventsDbContext"/> it maps <see cref="BusinessEventRow"/> to the table
    /// <c>yaf_business_events</c> (key <c>id</c> and <c>occurred_at</c>), tenant-owned with the <c>tenant</c> filter. For a context that
    /// implements <see cref="ISecurityEventsDbContext"/> it maps <see cref="SecurityEventRow"/> to the table <c>yaf_security_events</c> (key
    /// <c>id</c> and <c>occurred_at</c>), shared across tenants with no filter. For another context it maps neither.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IOutboxDbContext"/> it maps <see cref="OutboxRow"/> to the table <c>yaf_outbox</c> (key
    /// <c>id</c>), with the index of the relay's claim on <c>published_at</c>, <c>not_before</c> and <c>id</c> and an index on
    /// <c>partition_key</c>, both over the unpublished rows. For a context that implements <see cref="IInboxDbContext"/> it maps
    /// <see cref="InboxRow"/> to <c>yaf_inbox</c> (key <c>consumer</c> and <c>message_id</c>) and <see cref="InboxDeadRow"/> to
    /// <c>yaf_inbox_dead</c> (key <c>id</c>). Each is tenant-owned with the <c>tenant</c> filter. For another context it maps none of them.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IJobsDbContext"/> it maps <see cref="JobRow"/> to <c>yaf_jobs</c> (key <c>id</c>), with the
    /// claim's index on <c>queue</c>, <c>not_before</c> and <c>id</c> over the pending rows, the index on <c>queue</c> and
    /// <c>claimed_until</c> over the running rows, and the unique index on <c>tenant_id</c>, <c>name</c> and <c>dedup_key</c> over the
    /// pending and running rows that have a key; and <see cref="CronOccurrenceRow"/> to <c>yaf_cron_occurrences</c> (key <c>job_name</c> and
    /// <c>scheduled_for</c>). Both are shared across tenants with no filter. For another context it maps neither.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IProcessDbContext"/> it maps <see cref="ProcessStateRow"/> to <c>yaf_process_state</c> (key
    /// <c>id</c>), tenant-owned with the <c>tenant</c> filter, with a unique index on <c>tenant_id</c>, <c>process_type</c> and
    /// <c>correlation_key</c>. For another context it maps no such table.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IIdempotencyDbContext"/> it maps <see cref="IdempotencyRow"/> to <c>yaf_idempotency</c> (key
    /// <c>tenant_id</c> and <c>key</c>), tenant-owned with the <c>tenant</c> filter, with an index on <c>expires_at</c>. For another context it
    /// maps no such table.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="ILeasesDbContext"/> it maps <see cref="LeaseRow"/> to <c>yaf_leases</c> (key <c>name</c>),
    /// shared across tenants with no filter. For another context it maps no such table.
    /// </para>
    /// <para>
    /// For each protected member of a data class that implements <see cref="YAF.Application.Security.Protection.IProtectedData"/>, the
    /// length set on its <c>…Protected</c> member is the clear length of a <see cref="string"/> or <see cref="byte"/>[] value; for an
    /// <c>EmailAddress</c>, <c>Currency</c> or <c>Percentage</c> YAF uses its own maximum. YAF sets the column to the length of the longest
    /// ciphertext.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// protected override void OnModelCreating(ModelBuilder modelBuilder)
    /// {
    ///     modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
    ///     modelBuilder.ApplyYafModel(this);
    /// }
    /// </code>
    /// </example>
    public static void ApplyYafModel(this ModelBuilder modelBuilder, YafDbContext context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);
        TypedMemberConventions.MapComplexTypes(modelBuilder);
        ProtectionModel.Apply(modelBuilder, context);
        AuditModel.Apply(modelBuilder, context);
        EventsModel.Apply(modelBuilder, context);
        MessagingModel.Apply(modelBuilder, context);
        JobsModel.Apply(modelBuilder, context);
        ProcessModel.Apply(modelBuilder, context);
        IdempotencyModel.Apply(modelBuilder, context);
        LeasesModel.Apply(modelBuilder, context);
        TenantFilters.Apply(modelBuilder, context);
        modelBuilder.HasAnnotation(YafModelCheckConvention.AppliedAnnotation, true);
    }
}
