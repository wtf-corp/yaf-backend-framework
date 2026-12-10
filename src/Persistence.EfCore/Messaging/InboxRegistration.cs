using Microsoft.Extensions.DependencyInjection;

namespace YAF.Persistence.EfCore.Messaging;

// What UseInbox registers for the unit-of-work context; the inbox and dead-letter stores (T31) of plan 0027 register here. It refuses a
// context without IInboxDbContext and one that is not the unit-of-work context.
internal static class InboxRegistration
{
    internal static void Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
        => YafMessagingPersistenceExtensions.RequireUnitOfWorkContext<TContext>(
            services, typeof(IInboxDbContext), nameof(YafMessagingPersistenceExtensions.UseInbox));
}
