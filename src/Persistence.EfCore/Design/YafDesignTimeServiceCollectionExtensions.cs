using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Context;

namespace YAF.Persistence.EfCore.Design;

/// <summary>Registers what a design-time context factory for <c>dotnet ef</c> needs besides the service's own registrations.</summary>
public static class YafDesignTimeServiceCollectionExtensions
{
    /// <summary>
    /// Registers an <see cref="IExecutionContextAccessor"/> that has no execution context and, when no <see cref="TimeProvider"/> is
    /// registered, <see cref="TimeProvider.System"/>, so that a context registered with
    /// <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> resolves and builds its model outside a request.
    /// Call it only in an <c>IDesignTimeDbContextFactory&lt;TContext&gt;</c>, never in a running service.
    /// </summary>
    /// <param name="services">The services the design-time factory builds the context from.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <remarks>
    /// Building the model reads no context. A query through the context matches no tenant, so it returns no tenant-owned row, and a save
    /// throws <see cref="MissingExecutionContextException"/>.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
    /// builder.Services.AddYafDesignTimeContext();
    /// builder.AddCatalogInfrastructure();
    /// return builder.Services.BuildServiceProvider().GetRequiredService&lt;CatalogDbContext&gt;();
    /// </code>
    /// </example>
    public static IServiceCollection AddYafDesignTimeContext(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IExecutionContextAccessor, NoExecutionContextAccessor>();
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }

    // Design time has no request, so there is no context to read: whoever asks for one gets the exception a missing context throws.
    private sealed class NoExecutionContextAccessor : IExecutionContextAccessor
    {
        public IExecutionContext Current => throw new MissingExecutionContextException();
    }
}
