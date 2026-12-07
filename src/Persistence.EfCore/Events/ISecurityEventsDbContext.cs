using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the store of security events (<c>05</c> §2, §8; <c>09</c> §8): the table
/// <c>yaf_security_events</c>, written in transactions of its own, so that the event of a refused or rolled-back save is kept. Without it
/// security events still go to the log, the metric and the sinks, but are not stored.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="SecurityEventRow"/> for a context that implements this interface, and
/// not for another; the service's next <c>dotnet ef migrations add</c> creates the table. A security event may have no tenant, so the table
/// is shared across tenants and has no row-level security. Implement it on the unit-of-work context. The service never writes the rows
/// itself: the table is append-only.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), ISecurityEventsDbContext
/// {
///     public DbSet&lt;SecurityEventRow&gt; SecurityEvents => Set&lt;SecurityEventRow&gt;();
/// }
/// </code>
/// </example>
public interface ISecurityEventsDbContext
{
    /// <summary>Gets the rows of <c>yaf_security_events</c>: one per stored security event.</summary>
    DbSet<SecurityEventRow> SecurityEvents { get; }
}
