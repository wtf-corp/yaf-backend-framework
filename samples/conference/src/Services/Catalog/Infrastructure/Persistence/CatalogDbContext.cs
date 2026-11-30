using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence;

/// <summary>
/// The Catalog service's context. <see cref="InfrastructureModule.AddCatalogInfrastructure"/> registers it; its schema comes only from the
/// migrations in <c>Persistence/Migrations/</c> (05 §9).
/// </summary>
/// <param name="options">The options <c>AddYafPostgres</c> registers.</param>
/// <param name="services">What YAF's interceptors need.</param>
#region context
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options, IYafDbContextServices services) : YafDbContext(options, services)
{
    /// <summary>Gets the stored sessions.</summary>
    internal DbSet<SessionData> Sessions => Set<SessionData>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
        modelBuilder.ApplyYafModel(this);
    }
}
#endregion
