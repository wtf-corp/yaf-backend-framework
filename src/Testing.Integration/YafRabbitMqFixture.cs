using System.Security.Cryptography;
using Testcontainers.RabbitMq;
using Xunit;

namespace YAF.Testing.Integration;

/// <summary>
/// One RabbitMQ broker in a container for the tests that share this fixture, typically an xUnit collection (15 §3.2). Tests connect to
/// <see cref="ConnectionString"/>; the container is removed when the fixture is disposed.
/// </summary>
/// <remarks>
/// xUnit starts the container through <see cref="InitializeAsync"/> before the first test of the collection; Docker must be running. The
/// broker user's password is generated for each fixture and never leaves the connection string this fixture returns. Tests that share
/// the broker keep apart by the names of their exchanges and queues.
/// </remarks>
/// <example>
/// <code>
/// public sealed class RabbitMqTransportTests(YafRabbitMqFixture rabbit) : IClassFixture&lt;YafRabbitMqFixture&gt;
/// {
///     [Fact]
///     public async Task Publish_ReachesTheSubscriber()
///     {
///         var connectionString = rabbit.ConnectionString;
///         // …
///     }
/// }
/// </code>
/// </example>
public sealed class YafRabbitMqFixture : IAsyncLifetime
{
    /// <summary>The container image: the RabbitMQ release the sample's AppHost runs as well (ADR-0045), pinned in this one place.</summary>
    public const string Image = "rabbitmq:4.4";

    private readonly RabbitMqContainer _container = new RabbitMqBuilder(Image)
        .WithPassword(RandomNumberGenerator.GetHexString(32, lowercase: true))
        .Build();

    /// <summary>Gets the broker's AMQP URI, with the user and password of the container. Valid once the fixture has started.</summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <summary>Starts the container. xUnit calls this once, before the first test that uses the fixture.</summary>
    /// <returns>A task that completes when RabbitMQ accepts connections.</returns>
    public async ValueTask InitializeAsync() => await _container.StartAsync().ConfigureAwait(false);

    /// <summary>Stops and removes the container. xUnit calls this once, after the last test that uses the fixture.</summary>
    /// <returns>A task that completes when the container is gone.</returns>
    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
