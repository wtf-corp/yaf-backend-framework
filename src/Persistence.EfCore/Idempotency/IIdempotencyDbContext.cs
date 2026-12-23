using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Idempotency;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the store of idempotency keys (<c>05</c> §2, <c>04</c> §6): the table <c>yaf_idempotency</c>, one
/// row per tenant and key, written in the transaction of the idempotent command it records.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="IdempotencyRow"/> for a context that implements this interface, and
/// not for another; the service's next <c>dotnet ef migrations add</c> creates the table and its index on <c>expires_at</c>. The rows belong
/// to tenants, so the migration calls <c>EnableYafRowLevelSecurity("yaf_idempotency")</c> after <c>CreateTable</c>. The call is not
/// generated: on PostgreSQL the migrator refuses to finish when it is missing, and <c>RowLevelSecurityAssert</c> of
/// <c>YAF.Testing.Integration</c> fails a service's test. Implement it on the unit-of-work context and register the store with
/// <see cref="YafIdempotencyPersistenceExtensions.AddYafIdempotency{TContext}"/>. The service never reads or writes the rows itself.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class RegistrationsDbContext(DbContextOptions&lt;RegistrationsDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), IIdempotencyDbContext
/// {
///     public DbSet&lt;IdempotencyRow&gt; IdempotencyKeys => Set&lt;IdempotencyRow&gt;();
/// }
/// </code>
/// </example>
public interface IIdempotencyDbContext
{
    /// <summary>Gets the rows of <c>yaf_idempotency</c>: one per tenant and key of an idempotent command.</summary>
    DbSet<IdempotencyRow> IdempotencyKeys { get; }
}
