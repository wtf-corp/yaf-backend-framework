using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging;

namespace YAF.Messaging.RabbitMq;

/// <summary>Registers the RabbitMQ transport of integration messaging (<c>06</c> §6, §6.1).</summary>
public static class YafRabbitMqMessagingExtensions
{
    /// <summary>
    /// Registers the RabbitMQ transport under the key <c>RabbitMq</c>, its settings <see cref="RabbitMqTransportOptions"/>, bound from the section
    /// <c>Messaging:RabbitMq</c>, and its start checks. The host uses it when <c>Messaging:Transport</c> is <c>RabbitMq</c> and
    /// <see cref="YafMessagingBuilder.UseTransportFromConfiguration"/> is called; on another transport it opens no connection, and the
    /// values of <c>Messaging:RabbitMq</c> are still validated at start. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// Call it inside <see cref="YafMessagingExtensions.AddYafMessaging"/>, which binds <c>Messaging:App</c>, <c>Messaging:Service</c> and
    /// <c>Messaging:Transport</c>. The broker's AMQP URI is the connection string that <c>Messaging:RabbitMq:ConnectionName</c> names,
    /// <c>ConnectionStrings:rabbit</c> by default, the name the Aspire resource injects.
    /// <para>
    /// When the transport is selected, the start fails with an <see cref="OptionsValidationException"/> that names the key, never its value,
    /// when that connection string is not set or not an AMQP URI, when it does not use TLS (<c>amqps://</c>) outside Development, when a
    /// value of <c>Messaging:RabbitMq</c> is out of range, or when <c>Inbox:Retention</c> is not longer than
    /// <c>Messaging:RabbitMq:MaxDeliveries</c> × <c>Messaging:RabbitMq:RetryDelay</c>. The connection is opened when the transport is first
    /// used. With <c>Messaging:Topology</c> <c>Provision</c> or <c>Validate</c> that is the start's topology check, and a broker that
    /// cannot be reached fails the start. With <c>None</c> a host that only publishes starts. Once the host runs, an unreachable broker fails
    /// readiness (<c>yaf.messaging.transport</c>), naming the exception's type only.
    /// </para>
    /// </remarks>
    /// <param name="builder">The host's messaging builder.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafMessaging(messaging => messaging
    ///     .PublishEventsFrom(typeof(SessionPublishedV1).Assembly)
    ///     .AddRabbitMq()
    ///     .UseTransportFromConfiguration());   // Messaging:Transport = RabbitMq, ConnectionStrings:rabbit = amqps://…
    /// </code>
    /// </example>
    public static YafMessagingBuilder AddRabbitMq(this YafMessagingBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RabbitMqStartupCheck)))
        {
            return builder;
        }

        RabbitMqStartupCheck.Register(services);

        // Created when the transport is first resolved, which only a host on RabbitMq does; it connects on its first use. A missing connection
        // string is reported by the start check before anything resolves the transport.
        services.TryAddSingleton(provider =>
        {
            var name = provider.GetRequiredService<IOptions<RabbitMqTransportOptions>>().Value.ConnectionName;
            var uri = provider.GetRequiredService<IConfiguration>().GetConnectionString(name);
            return new RabbitMqConnection(
                uri is { Length: > 0 } ? uri : throw new InvalidOperationException($"ConnectionStrings:{name} is not set: the RabbitMQ transport connects to the broker's AMQP URI it holds."),
                provider.GetRequiredService<ILogger<RabbitMqConnection>>());
        });
        RabbitMqTransport.Register(services);
        return builder;
    }
}
