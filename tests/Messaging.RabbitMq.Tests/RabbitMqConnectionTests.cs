using Microsoft.Extensions.Logging.Testing;
using RabbitMQ.Client.Events;
using YAF.Messaging.RabbitMq;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §6 (health); plan 0030, T11: the host's connection reads as open after a recovery that followed a block, and a disposal that overlaps
// its first use leaves no connection behind.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqConnectionTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // The unblock went to the connection the broker blocked; the recovered connection may never get it (research §3).
    [Fact]
    public async Task RecoveredAfterABlock_IsOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>());
        await using var disposal = connection.ConfigureAwait(false);
        await connection.GetAsync(ct);
        await connection.OnBlockedAsync(this, new ConnectionBlockedEventArgs("low on memory", ct));

        await connection.OnRecoveredAsync(this, AsyncEventArgs.Empty);

        connection.IsOpen.Should().BeTrue();
    }

    // The first use is opening the connection when the disposal starts; it finishes after the disposal has begun.
    [Fact]
    public async Task GetAsync_AfterDispose_ThrowsAndOpensNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>());
        var opening = connection.GetAsync(ct).AsTask();

        var disposing = connection.DisposeAsync().AsTask();

        await opening.Invoking(task => task).Should().ThrowAsync<ObjectDisposedException>();
        await disposing.WaitAsync(s_timeout, ct);
        connection.IsOpen.Should().BeFalse();
    }
}
