using Microsoft.Extensions.Hosting;
using YAF.Application.Messaging;
using YAF.Core.Messaging;

namespace YAF.Testing;

/// <summary>
/// An integration event publisher for application tests: records every event passed to <see cref="Publish{T}"/> with its options, in order,
/// and sends nothing. There is no outbox and no unit of work behind it.
/// </summary>
/// <remarks>Refuses to be created in the Production environment. The fake is not thread-safe.</remarks>
/// <example>
/// <code>
/// var publisher = new RecordingIntegrationEventPublisher();
/// var handler = new PublishSessionPublished(publisher, sessions);
///
/// await handler.HandleAsync(new SessionPublished(sessionId), ct);
///
/// publisher.Published&lt;SessionPublishedV1&gt;().Should().ContainSingle();
/// publisher.Published()[0].Options!.PartitionKey.Should().Be(sessionId.ToString());
/// </code>
/// </example>
public sealed class RecordingIntegrationEventPublisher : IIntegrationEventPublisher
{
    private readonly List<(IIntegrationEvent Event, PublishOptions? Options)> _published = [];

    /// <summary>Creates a publisher that has recorded no event.</summary>
    /// <param name="environment">The host's environment, when a host creates the fake; <see langword="null"/> in a unit test.</param>
    /// <exception cref="InvalidOperationException"><paramref name="environment"/> is Production.</exception>
    public RecordingIntegrationEventPublisher(IHostEnvironment? environment = null)
    {
        if (environment?.IsProduction() == true)
        {
            throw new InvalidOperationException("RecordingIntegrationEventPublisher is a test double and does not run in the Production environment.");
        }
    }

    /// <summary>Gets every event passed to <see cref="Publish{T}"/>, in order, with the options it was published with.</summary>
    /// <returns>The recorded events and their options; empty when none was published.</returns>
    /// <remarks>A method, not a property, so that it can share its name with <see cref="Published{T}"/>.</remarks>
    public IReadOnlyList<(IIntegrationEvent Event, PublishOptions? Options)> Published() => _published.AsReadOnly();

    /// <summary>Gets the recorded events of type <typeparamref name="T"/>, in order.</summary>
    /// <typeparam name="T">The event type to select; events of a type derived from it are selected too.</typeparam>
    /// <returns>The events of type <typeparamref name="T"/>; empty when none was published.</returns>
    public IReadOnlyList<T> Published<T>()
        where T : IIntegrationEvent
        => [.. _published.Select(p => p.Event).OfType<T>()];

    /// <summary>Records <paramref name="integrationEvent"/> and <paramref name="options"/>.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="integrationEvent">The event to record.</param>
    /// <param name="options">The options to record; <see langword="null"/> is recorded as given.</param>
    /// <exception cref="ArgumentNullException"><paramref name="integrationEvent"/> is <see langword="null"/>.</exception>
    public void Publish<T>(T integrationEvent, PublishOptions? options = null)
        where T : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        _published.Add((integrationEvent, options));
    }
}
