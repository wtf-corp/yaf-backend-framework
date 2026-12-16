namespace YAF.Persistence.EfCore.Workers;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the store of leases (<c>05</c> §2, §10; <c>07</c> §4): the table <c>yaf_leases</c>, one row per
/// name, which says which instance of the service holds the name's lock when that lock is not a session advisory lock.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="LeaseRow"/> for a context that implements this interface, and not for
/// another; the service's next <c>dotnet ef migrations add</c> creates the table. The table holds no tenant's data, so its row is shared across
/// tenants and the migration adds no row-level security to it. The interface shows no set of rows: the service never reads or writes them
/// itself.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), ILeasesDbContext;
/// </code>
/// </example>
public interface ILeasesDbContext;
