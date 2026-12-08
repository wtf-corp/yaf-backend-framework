using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Application.BusinessEvents;
using YAF.Application.Security;
using YAF.Persistence.EfCore.Migrator;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// Registers the services of the business and security event stores for a context (<c>05</c> §8). <c>AddYafDbContext</c> calls it once per
/// context, so that the event stores' registrations stay in this file. A context that implements <see cref="IBusinessEventsDbContext"/>
/// gets the <see cref="BusinessEventRecorder{TContext}"/>, scoped as the context it adds the rows to, in place of the no-op recorder of
/// <c>AddYafApplication</c>; a recorder of the app's own is kept. A context that implements
/// <see cref="ISecurityEventsDbContext"/> gets the <see cref="SecurityEventStore"/>, a singleton <see cref="ISecurityEventSink"/>, and its
/// <see cref="SecurityEventWriterService{TContext}"/>, a hosted singleton; neither takes a scoped service. These services are the host's, not
/// bound per context, so a second context that implements either interface is refused with an <see cref="InvalidOperationException"/>
/// naming both (<c>05</c> §5).
/// </summary>
internal static class EventsRegistration
{
    public static IServiceCollection Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        if (typeof(IBusinessEventsDbContext).IsAssignableFrom(typeof(TContext)))
        {
            RefuseSecond<BusinessEventsContext>(services, typeof(TContext), nameof(IBusinessEventsDbContext));
            services.AddSingleton(new BusinessEventsContext(typeof(TContext)));

            // The no-op recorder is the one implementation in YAF.Application.
            var noOp = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(IBusinessEventRecorder)
                && descriptor.ImplementationType?.Assembly == typeof(IBusinessEventRecorder).Assembly);
            if (noOp is not null)
            {
                services.Remove(noOp);
            }

            services.TryAddScoped<IBusinessEventRecorder, BusinessEventRecorder<TContext>>();
        }

        if (typeof(ISecurityEventsDbContext).IsAssignableFrom(typeof(TContext)))
        {
            RefuseSecond<SecurityEventsContext>(services, typeof(TContext), nameof(ISecurityEventsDbContext));
            services.AddSingleton(new SecurityEventsContext(typeof(TContext)));
            services.AddSingleton<SecurityEventStore>();
            services.AddSingleton<ISecurityEventSink>(provider => provider.GetRequiredService<SecurityEventStore>());

            // The descriptors are read once the container is built, when every hosted service is registered.
            services.AddHostedService(provider =>
                ActivatorUtilities.CreateInstance<SecurityEventWriterService<TContext>>(provider, services.Any(IsMigratorWorker)));
        }

        return services;
    }

    private static void RefuseSecond<TRecord>(IServiceCollection services, Type context, string contextInterface)
        where TRecord : RegisteredContext
    {
        var first = services.Select(descriptor => descriptor.ImplementationInstance).OfType<TRecord>().FirstOrDefault();
        if (first is not null)
        {
            throw new InvalidOperationException(
                $"{context.FullName} implements {contextInterface}, and so does {first.Context.FullName}, registered before it: the framework "
                + $"tables live in one context of the host. Keep them in {first.Context.Name}.");
        }
    }

    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition() == typeof(MigratorWorker<>);

    // Record the one context of the host that implements IBusinessEventsDbContext, and the one that implements ISecurityEventsDbContext.
    private abstract record RegisteredContext(Type Context);

    private sealed record BusinessEventsContext(Type Context) : RegisteredContext(Context);

    private sealed record SecurityEventsContext(Type Context) : RegisteredContext(Context);
}
