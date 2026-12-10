using Microsoft.Extensions.DependencyInjection;

namespace YAF.Persistence.EfCore.Messaging;

// What UseOutbox registers for the unit-of-work context; the store (T29) and the operator's port (T32) of plan 0027 register here. It refuses
// a context without IOutboxDbContext and one that is not the unit-of-work context.
internal static class OutboxRegistration
{
    internal static void Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
        => YafMessagingPersistenceExtensions.RequireUnitOfWorkContext<TContext>(
            services, typeof(IOutboxDbContext), nameof(YafMessagingPersistenceExtensions.UseOutbox));
}
