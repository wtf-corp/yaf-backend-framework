using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Infrastructure.Messaging.Consuming;

namespace YAF.Persistence.EfCore.Messaging;

// What UseInbox registers for the unit-of-work context: the inbox and dead-letter stores (T31 of plan 0027), each on the scope's context. It
// refuses a context without IInboxDbContext and one that is not the unit-of-work context.
internal static class InboxRegistration
{
    internal static void Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        YafMessagingPersistenceExtensions.RequireUnitOfWorkContext<TContext>(
            services, typeof(IInboxDbContext), nameof(YafMessagingPersistenceExtensions.UseInbox));
        services.TryAddScoped<IInboxStore>(provider =>
            new EfInboxStore(provider.GetRequiredService<TContext>(), provider.GetRequiredService<TimeProvider>()));
        services.TryAddScoped<IDeadLetterStore>(provider => new EfDeadLetterStore(provider.GetRequiredService<TContext>()));
    }
}
