using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Authorization;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.ReadModels;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Repositories;

namespace YAF.Samples.Conference.Catalog.Infrastructure;

/// <summary>Adds the Catalog service's storage to a host.</summary>
public static class InfrastructureModule
{
    /// <summary>
    /// Adds <see cref="CatalogDbContext"/> on PostgreSQL over the connection string <c>ConnectionStrings:catalog</c>, the session repository
    /// and the session read model. Calling it again registers nothing.
    /// <para>
    /// It also registers the catalog's database migrator, which the worker of <c>Catalog.Migrator</c> runs: it connects with
    /// <c>ConnectionStrings:catalog-migrator</c> and grants the role named by <c>Postgres:Roles:catalog:Runtime</c>. The API reads neither key.
    /// </para>
    /// <para>
    /// In the Development environment only, it registers <see cref="DevelopmentPrivilegeSource"/>, which grants what the section
    /// <c>DevelopmentPrivileges</c> says and validates it at startup, unless the host registered an <see cref="IPrivilegeSource"/> first. Elsewhere the host must register its own.
    /// </para>
    /// </summary>
    /// <param name="builder">The host's builder. Its services must also hold the application layer and an execution context accessor.</param>
    /// <returns><paramref name="builder"/>.</returns>
    public static IHostApplicationBuilder AddCatalogInfrastructure(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        #region registration
        builder.AddYafPostgres<CatalogDbContext>("catalog");
        builder.Services.TryAddScoped<ISessionRepository, SessionRepository>();
        builder.Services.TryAddScoped<ISessionReadModel, SessionReadModel>();
        #endregion

        // A Development-only stand-in (ADR-0015): the Catalog service keeps no grants of its own.
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddYafOptions<DevelopmentPrivilegesOptions>(DevelopmentPrivilegesOptions.Section);
            builder.Services.TryAddSingleton<IPrivilegeSource, DevelopmentPrivilegeSource>();
        }

        return builder;
    }
}
