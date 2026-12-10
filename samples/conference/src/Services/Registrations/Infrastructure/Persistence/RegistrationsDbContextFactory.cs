using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.Design;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

/// <summary>
/// Creates the context for <c>dotnet ef</c> from the registrations of <see cref="InfrastructureModule.AddRegistrationsInfrastructure"/>, so
/// the migrations see the model the service builds. <c>dotnet ef</c> builds the model only: it never opens the connection and saves nothing.
/// </summary>
internal sealed class RegistrationsDbContextFactory : IDesignTimeDbContextFactory<RegistrationsDbContext>
{
    public RegistrationsDbContext CreateDbContext(string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:registrations", "Host=localhost;Database=registrations")]);

        // Building the model reads no execution context; a save, which needs one, fails.
        builder.Services.AddYafDesignTimeContext();
        builder.AddRegistrationsInfrastructure();

        // The provider lives as long as the design-time process; the context it returns is disposed by its caller.
        return builder.Services.BuildServiceProvider().GetRequiredService<RegistrationsDbContext>();
    }
}
