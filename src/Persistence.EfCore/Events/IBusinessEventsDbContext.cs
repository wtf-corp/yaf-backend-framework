using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the store of business events (<c>05</c> §2, §8): the table <c>yaf_business_events</c>, written in
/// the transaction of the unit of work. Without it business events are not stored.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="BusinessEventRow"/> for a context that implements this interface, and
/// not for another; the service's next <c>dotnet ef migrations add</c> creates the table. The rows belong to tenants, so the migration calls
/// <c>EnableYafRowLevelSecurity</c> for the table after <c>CreateTable</c>, as for a table of the service's own. Implement it on the
/// unit-of-work context. The service never writes the rows itself: the table is append-only.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), IBusinessEventsDbContext
/// {
///     public DbSet&lt;BusinessEventRow&gt; BusinessEvents => Set&lt;BusinessEventRow&gt;();
/// }
/// </code>
/// </example>
public interface IBusinessEventsDbContext
{
    /// <summary>Gets the rows of <c>yaf_business_events</c>: one per recorded business event.</summary>
    DbSet<BusinessEventRow> BusinessEvents { get; }
}
