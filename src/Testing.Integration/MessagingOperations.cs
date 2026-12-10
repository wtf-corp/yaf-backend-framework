using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Health;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Testing.Integration;

/// <summary>
/// Reads and drives the integration messaging of a host on the in-memory transport from a test (15 §3.2): what it published, what it
/// dead-lettered, an event handed to its consumers as a broker would deliver it, a message delivered again, and waiting until the host is
/// idle. <c>factory.Messaging</c> gives it for the app of a <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}"/>,
/// <see cref="For"/> for any host.
/// </summary>
/// <remarks>
/// The operations reach the in-memory transport the host resolves as its <see cref="IMessageTransport"/>; the transport is per host, so two
/// hosts do not see each other's messages. They write no envelope themselves: the transport writes and reads every envelope.
/// </remarks>
/// <example>
/// <code>
/// await app.SeedAsync(tenant, actor, services => services.GetRequiredService&lt;IDispatcher&gt;().SendAsync(new PublishSession(id)).AsTask());
/// await app.Messaging.WaitForIdleAsync();
/// app.Messaging.Published&lt;SessionPublishedV1&gt;().Should().ContainSingle();
///
/// await app.Messaging.DeliverAsync(new SessionPublishedV1(id, "Keynote"), tenant);
/// await app.Messaging.WaitForIdleAsync();
/// </code>
/// </example>
public sealed class MessagingOperations
{
    private static readonly TimeSpan s_step = TimeSpan.FromMilliseconds(10);

    private readonly InMemoryTransport _transport;
    private readonly IServiceProvider _services;

    private MessagingOperations(InMemoryTransport transport, IServiceProvider services)
    {
        _transport = transport;
        _services = services;
    }

    /// <summary>Gets the messages the host's consumers dead-lettered and that were not delivered again, in the order they were
    /// dead-lettered; a copy, taken at each read.</summary>
    public IReadOnlyList<DeadLetteredMessage> DeadLetters => _transport.DeadLetters;

    /// <summary>Gives the operations for the host whose services <paramref name="hostServices"/> are, such as a host a test builds without
    /// the factory.</summary>
    /// <param name="hostServices">The services of a host that calls <c>AddYafMessaging</c> with <c>UseTransportFromConfiguration</c>.</param>
    /// <returns>The operations over the host's in-memory transport.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hostServices"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The host registers no transport, since it does not call <c>AddYafMessaging</c> with
    /// <c>UseTransportFromConfiguration</c>; or its <c>Messaging:Transport</c> is not <c>InMemory</c>.</exception>
    public static MessagingOperations For(IServiceProvider hostServices)
    {
        ArgumentNullException.ThrowIfNull(hostServices);
        if (!hostServices.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IMessageTransport)))
        {
            throw new InvalidOperationException(
                "The host has no message transport: call AddYafMessaging with UseTransportFromConfiguration() and set Messaging:Transport to InMemory.");
        }

        var transport = hostServices.GetRequiredService<IMessageTransport>();
        return transport is InMemoryTransport inMemory
            ? new MessagingOperations(inMemory, hostServices)
            : throw new InvalidOperationException(
                $"The host's transport is {transport.Name}; these operations need the in-memory one: set Messaging:Transport to {InMemoryTransport.Key}.");
    }

    /// <summary>Returns the events of type <typeparamref name="T"/> the host published, in the order it published them.</summary>
    /// <typeparam name="T">The integration event type.</typeparam>
    /// <returns>The payloads; a copy, taken at each call. Call <see cref="WaitForIdleAsync"/> first, so that the outbox relay has published
    /// what the host committed.</returns>
    public IReadOnlyList<T> Published<T>()
        where T : IIntegrationEvent => _transport.PublishedEvents<T>();

    /// <summary>Hands <paramref name="integrationEvent"/> to the host's consumers that take its type, as a broker would deliver it from another
    /// service, in an envelope with a new message id; the call returns once it is queued.</summary>
    /// <typeparam name="T">The integration event type; the host registers it with <c>PublishEventsFrom</c>.</typeparam>
    /// <param name="integrationEvent">The event.</param>
    /// <param name="tenant">The envelope's tenant, under which the handlers run.</param>
    /// <param name="initiator">The envelope's initiator, whose id the handlers' changes are stamped with; it grants them no permission.</param>
    /// <param name="partitionKey">The envelope's partition key, if any.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the message is queued; <see cref="WaitForIdleAsync"/> waits for its handlers.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="integrationEvent"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The host does not register <typeparamref name="T"/>.</exception>
    public Task DeliverAsync<T>(T integrationEvent, TenantId tenant, PrincipalRef? initiator = null, string? partitionKey = null, CancellationToken ct = default)
        where T : IIntegrationEvent => _transport.DeliverAsync(integrationEvent, tenant, initiator, partitionKey, ct).AsTask();

    /// <summary>Delivers the message with <paramref name="messageId"/> again with that id: a dead letter to its consumer, which takes it out of
    /// <see cref="DeadLetters"/>, or a message delivered before to the consumers that took it, as a broker's duplicate.</summary>
    /// <param name="messageId">The message id, such as <see cref="DeadLetteredMessage.MessageId"/>.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the message is queued.</returns>
    /// <exception cref="InvalidOperationException">The transport delivered no message with <paramref name="messageId"/>.</exception>
    public Task RedeliverAsync(MessageId messageId, CancellationToken ct = default) =>
        _transport.RedeliverAsync(messageId.Value, ct).AsTask();

    /// <summary>Waits until the host is idle: its outbox relay has published every row that is due and not parked, and no message is queued or
    /// in a handler, also what a handler published in turn.</summary>
    /// <param name="ct">Cancels the wait.</param>
    /// <returns>A task that completes when the host is idle.</returns>
    /// <remarks>The relay is woken rather than awaited for its poll interval, so the host's clock need not move. The wait ends only when no
    /// row is open but parked ones, so it does not end while a row waits for its backoff after a failed publish (on the host's clock), nor
    /// while a row is held behind a parked row of its partition key; pass <paramref name="ct"/> with a timeout where a test may leave such
    /// a row. In a host without an outbox only the transport is awaited. The host must be running.</remarks>
    public async Task WaitForIdleAsync(CancellationToken ct = default)
    {
        var relay = _services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IOutboxStore));
        while (true)
        {
            await _transport.WaitForIdleAsync(ct).ConfigureAwait(false);
            if (!relay)
            {
                return;
            }

            // Idle now and, with the same count at the end, all along: no handler ran, so none committed a row the measurements miss. The
            // second measurement starts after the first has ended, so after this point: it sees every row committed before it.
            var busyPeriods = _transport.BusyPeriods;
            if (!_transport.WaitForIdleAsync(ct).IsCompleted)
            {
                continue;
            }

            await NextMeasurementAsync(ct).ConfigureAwait(false);
            var backlog = await NextMeasurementAsync(ct).ConfigureAwait(false);
            if (backlog.Pending == backlog.Parked && _transport.WaitForIdleAsync(ct).IsCompleted && _transport.BusyPeriods == busyPeriods)
            {
                return;
            }
        }
    }

    // Wakes the relay and waits for the backlog it measures after the cycles of that wake-up.
    private async Task<OutboxBacklog> NextMeasurementAsync(CancellationToken ct)
    {
        var monitor = _services.GetRequiredService<OutboxBacklogMonitor>();
        var before = monitor.Last;
        _services.GetRequiredService<OutboxSignal>().Notify();
        while (true)
        {
            if (monitor.Last is { } backlog && !ReferenceEquals(backlog, before))
            {
                return backlog;
            }

            await Task.Delay(s_step, TimeProvider.System, ct).ConfigureAwait(false);
        }
    }
}
