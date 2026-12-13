using Microsoft.Extensions.Hosting;
using YAF.Infrastructure.Messaging;
using YAF.Messaging.RabbitMq;
using YAF.Persistence.EfCore.Messaging;
using YAF.Samples.Conference.Registrations.Application.Sessions.RefreshSessionSummary;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Messaging;

/// <summary>Adds the Registrations service's integration messaging to a host.</summary>
internal static class MessagingModule
{
    /// <summary>
    /// Adds the integration event handlers of the application layer, with the inbox in <see cref="RegistrationsDbContext"/>, on the transport
    /// that <c>Messaging:Transport</c> names: <c>InMemory</c>, which the Development settings choose for a service run on its own, or
    /// <c>RabbitMq</c>, on the broker of <c>ConnectionStrings:rabbit</c>. The service publishes no integration event, so it has no outbox.
    /// </summary>
    /// <param name="builder">The host's builder, to which <see cref="RegistrationsDbContext"/> has been added.</param>
    /// <returns><paramref name="builder"/>.</returns>
    internal static IHostApplicationBuilder AddRegistrationsMessaging(this IHostApplicationBuilder builder) =>
        builder.AddYafMessaging(messaging => messaging
            .UseInbox<RegistrationsDbContext>()
            .AddHandlersFrom<RefreshSessionSummaryCommand>()
            .AddRabbitMq()
            .UseTransportFromConfiguration());
}
