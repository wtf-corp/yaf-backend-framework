using Microsoft.Extensions.DependencyInjection;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// Registers the services of the business and security event stores for a context (<c>05</c> §8). <c>AddYafDbContext</c> calls it once per
/// context, so that the event stores' registrations stay in this file. Nothing is registered yet: the business event recorder and the
/// security event store are added here.
/// </summary>
internal static class EventsRegistration
{
    public static IServiceCollection Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
        => services;
}
