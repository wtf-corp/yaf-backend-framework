using Microsoft.Extensions.Hosting;
using YAF.Application.Configuration;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Messaging;

/// <summary>Registers integration messaging: event types, handlers, transport and the settings of the outbox and inbox (<c>06</c> §6).</summary>
public static class YafMessagingExtensions
{
    /// <summary>
    /// Registers integration messaging for the host: <see cref="MessagingOptions"/>, <see cref="OutboxOptions"/> and <see cref="InboxOptions"/>
    /// through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the sections <c>Messaging</c>, <c>Outbox</c> and
    /// <c>Inbox</c>, and the event types, handlers and transport that <paramref name="configure"/> names. Calling it again registers nothing
    /// twice; the event types and handlers of every call are kept.
    /// </summary>
    /// <remarks>
    /// <c>Messaging:App</c>, <c>Messaging:Service</c> and <c>Messaging:Transport</c> are required: without one the host does not start, and the
    /// failure names the key. A host that runs the migrator worker of <c>YAF.Persistence.EfCore</c> neither publishes nor consumes, so it
    /// requires none of them and resolves no transport, even when the worker is added after this call; a value it is given is still checked
    /// against its range.
    /// <para>
    /// It registers the <see cref="YAF.Application.Messaging.IIntegrationEventPublisher"/> only when an outbox store is registered before
    /// this call or inside <paramref name="configure"/>, as <c>UseOutbox</c> does; a publisher registered before is kept. A host without an
    /// outbox has no publisher: a service that injects one there fails when the container is validated on build, as in Development, and
    /// otherwise when it is first resolved.
    /// </para>
    /// </remarks>
    /// <param name="builder">The host's builder.</param>
    /// <param name="configure">Names the event types, the handlers and the transport.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">An event type or a handler is refused; see <see cref="YafMessagingBuilder"/>.</exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafMessaging(messaging => messaging
    ///     .PublishEventsFrom(typeof(SessionPublishedV1).Assembly)
    ///     .AddHandlersFrom&lt;ApplicationModule&gt;()
    ///     .UseTransportFromConfiguration());   // Messaging:Transport = InMemory
    /// </code>
    /// </example>
    public static IHostApplicationBuilder AddYafMessaging(this IHostApplicationBuilder builder, Action<YafMessagingBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var registry = MessagingRegistration.Add(builder.Services);
        configure(new YafMessagingBuilder(builder.Services, registry));
        OutboxEngineRegistration.AddPublisher(builder.Services);
        OutboxEngineRegistration.RequireKeyRing(builder.Services, registry);
        return builder;
    }
}
