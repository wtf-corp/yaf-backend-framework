using Microsoft.Extensions.Hosting;
using YAF.Infrastructure.Messaging;
using YAF.Messaging.RabbitMq;
using YAF.Persistence.EfCore.Messaging;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Samples.Conference.Registrations.Application.Sessions.RefreshSessionSummary;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Messaging;

/// <summary>Adds the Registrations service's integration messaging to a host.</summary>
internal static class MessagingModule
{
    /// <summary>
    /// Adds integration messaging with the outbox and the inbox in <see cref="RegistrationsDbContext"/>: the event types of
    /// <c>Conference.Contracts.Registrations</c>, which the service publishes, and the integration event handlers of the application layer, on
    /// the transport that <c>Messaging:Transport</c> names: <c>InMemory</c>, which the Development settings choose for a service run on its
    /// own, or <c>RabbitMq</c>, on the broker of <c>ConnectionStrings:rabbit</c>.
    /// </summary>
    /// <param name="builder">The host's builder, to which <see cref="RegistrationsDbContext"/> has been added.</param>
    /// <returns><paramref name="builder"/>.</returns>
    internal static IHostApplicationBuilder AddRegistrationsMessaging(this IHostApplicationBuilder builder) =>
        builder.AddYafMessaging(messaging => messaging
            .UseOutbox<RegistrationsDbContext>()
            .UseInbox<RegistrationsDbContext>()
            .PublishEventsFrom(typeof(ReserveSeatRequestedV1).Assembly)
            .AddHandlersFrom<RefreshSessionSummaryCommand>()
            .AddRabbitMq()
            .UseTransportFromConfiguration());
}
