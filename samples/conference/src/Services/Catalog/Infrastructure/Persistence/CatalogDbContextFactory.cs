using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.Design;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence;

/// <summary>
/// Creates the context for <c>dotnet ef</c> from the registrations of <see cref="InfrastructureModule.AddCatalogInfrastructure"/>, so the
/// migrations see the model the service builds. <c>dotnet ef</c> builds the model only: it never opens the connection and saves nothing.
/// </summary>
internal sealed class CatalogDbContextFactory : IDesignTimeDbContextFactory<CatalogDbContext>
{
    #region design-time-factory
    public CatalogDbContext CreateDbContext(string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:catalog", "Host=localhost;Database=catalog")]);

        // Building the model reads no execution context; a save, which needs one, fails.
        builder.Services.AddYafDesignTimeContext();
        builder.AddCatalogInfrastructure();

        // The provider lives as long as the design-time process; the context it returns is disposed by its caller.
        return builder.Services.BuildServiceProvider().GetRequiredService<CatalogDbContext>();
    }
    #endregion
}
