using Microsoft.Extensions.DependencyInjection;
using YAF.Application.UnitOfWork;
using YAF.Infrastructure.Messaging;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>Names the context that holds the outbox and the inbox of a host's integration messaging (<c>06</c> §3, §4, §6).</summary>
public static class YafMessagingPersistenceExtensions
{
    /// <summary>
    /// Keeps the host's outbox in <typeparamref name="TContext"/>, the table <c>yaf_outbox</c>: a published integration event is written there
    /// in the transaction of the unit of work that publishes it, and the relay publishes it from there. Calling it again registers nothing
    /// twice.
    /// </summary>
    /// <remarks>
    /// A host has one outbox, in the context its unit of work runs on: the first context registered with
    /// <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/>. Register it before calling
    /// <see cref="YafMessagingExtensions.AddYafMessaging"/>.
    /// </remarks>
    /// <typeparam name="TContext">The unit-of-work context; it implements <see cref="IOutboxDbContext"/>.</typeparam>
    /// <param name="builder">The host's messaging builder.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TContext"/> does not implement <see cref="IOutboxDbContext"/>, or it is not the unit-of-work context, also when no
    /// context is registered yet. The message names the context and, when there is one, the unit-of-work context.
    /// </exception>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafPostgres&lt;CatalogDbContext&gt;("catalog");
    /// builder.AddYafMessaging(messaging => messaging
    ///     .UseOutbox&lt;CatalogDbContext&gt;()
    ///     .PublishEventsFrom(typeof(SessionPublishedV1).Assembly)
    ///     .UseTransportFromConfiguration());
    /// </code>
    /// </example>
    public static YafMessagingBuilder UseOutbox<TContext>(this YafMessagingBuilder builder)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        OutboxRegistration.Add<TContext>(builder.Services);
        return builder;
    }

    /// <summary>
    /// Keeps the host's inbox in <typeparamref name="TContext"/>, the tables <c>yaf_inbox</c> and <c>yaf_inbox_dead</c>: a consumer records a
    /// handled message there in the transaction of its handler, and the consumer runtime keeps there what it dead-letters on a transport
    /// without <c>DeadLetter</c>. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// A host has one inbox, in the context its unit of work runs on: the first context registered with
    /// <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/>. Register it before calling
    /// <see cref="YafMessagingExtensions.AddYafMessaging"/>.
    /// </remarks>
    /// <typeparam name="TContext">The unit-of-work context; it implements <see cref="IInboxDbContext"/>.</typeparam>
    /// <param name="builder">The host's messaging builder.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TContext"/> does not implement <see cref="IInboxDbContext"/>, or it is not the unit-of-work context, also when no
    /// context is registered yet. The message names the context and, when there is one, the unit-of-work context.
    /// </exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafMessaging(messaging => messaging
    ///     .UseInbox&lt;RegistrationsDbContext&gt;()
    ///     .AddHandlersFrom&lt;ApplicationModule&gt;()
    ///     .UseTransportFromConfiguration());
    /// </code>
    /// </example>
    public static YafMessagingBuilder UseInbox<TContext>(this YafMessagingBuilder builder)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        InboxRegistration.Add<TContext>(builder.Services);
        return builder;
    }

    // Refuses a context without the table's interface, and one that is not the context of the unit of work AddYafDbContext registered
    // (plan 0027, deviation 16): the rows are written in that unit of work's transaction.
    internal static void RequireUnitOfWorkContext<TContext>(IServiceCollection services, Type contextInterface, string method)
        where TContext : YafDbContext
    {
        if (!contextInterface.IsAssignableFrom(typeof(TContext)))
        {
            throw new InvalidOperationException(
                $"{method}<{typeof(TContext).Name}>: {typeof(TContext).FullName} does not implement {contextInterface.Name}, so its model has "
                + $"no table for it. Implement {contextInterface.Name} on the context and add a migration.");
        }

        var unitOfWork = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(IUnitOfWork) && !descriptor.IsKeyedService)
            ?.ImplementationType;
        var unitOfWorkContext = unitOfWork is { IsGenericType: true } && unitOfWork.GetGenericTypeDefinition() == typeof(EfUnitOfWork<>)
            ? unitOfWork.GetGenericArguments()[0]
            : null;
        if (unitOfWorkContext != typeof(TContext))
        {
            throw new InvalidOperationException(unitOfWorkContext is null
                ? $"{method}<{typeof(TContext).Name}>: no unit-of-work context is registered. Register {typeof(TContext).FullName} with "
                    + "AddYafDbContext or AddYafPostgres first, before AddYafMessaging."
                : $"{method}<{typeof(TContext).Name}>: {typeof(TContext).FullName} is not the unit-of-work context; "
                    + $"{unitOfWorkContext.FullName} is, and a host keeps its outbox and inbox in that one context. Use {unitOfWorkContext.Name}.");
        }
    }
}
