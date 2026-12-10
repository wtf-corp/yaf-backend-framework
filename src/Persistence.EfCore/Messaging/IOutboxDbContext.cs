using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the outbox (<c>05</c> §2, <c>06</c> §3): the table <c>yaf_outbox</c>, written in the transaction
/// of the unit of work that publishes an integration event.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="OutboxRow"/> for a context that implements this interface, and not
/// for another; the service's next <c>dotnet ef migrations add</c> creates the table and its two indexes. The rows belong to tenants, so the
/// migration calls <c>EnableYafRowLevelSecurity</c> for the table after <c>CreateTable</c>, as for a table of the service's own. Implement it
/// on the unit-of-work context and name that context in <see cref="YafMessagingPersistenceExtensions.UseOutbox{TContext}"/>. The service
/// never reads or writes the rows itself.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), IOutboxDbContext
/// {
///     public DbSet&lt;OutboxRow&gt; Outbox => Set&lt;OutboxRow&gt;();
/// }
/// </code>
/// </example>
public interface IOutboxDbContext
{
    /// <summary>Gets the rows of <c>yaf_outbox</c>: one per published integration message.</summary>
    DbSet<OutboxRow> Outbox { get; }
}
