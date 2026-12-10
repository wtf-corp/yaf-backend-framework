using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Persistence.EfCore.Messaging;

// What UseOutbox registers for the unit-of-work context: the store (T29) on the scope's context, and the operator's port (T32) of plan 0027.
// It refuses a context without IOutboxDbContext and one that is not the unit-of-work context.
internal static class OutboxRegistration
{
    internal static void Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        YafMessagingPersistenceExtensions.RequireUnitOfWorkContext<TContext>(
            services, typeof(IOutboxDbContext), nameof(YafMessagingPersistenceExtensions.UseOutbox));
        services.TryAddScoped<IOutboxStore>(provider => new EfOutboxStore(
            provider.GetRequiredService<TContext>(), provider.GetRequiredService<IOutboxClaims>, provider.GetRequiredService<TimeProvider>()));
    }
}
