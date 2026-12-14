using Microsoft.Extensions.Logging.Testing;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using YAF.Messaging.RabbitMq;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §6 (health); plan 0030, T11: the host's connection reads as open after a recovery that followed a block, and a disposal that overlaps
// its first use leaves no connection behind. Plan 0031, T4: every caller queued behind the disposal throws.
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

    // The first use is opening the connection when the disposal starts; it finishes after the disposal has begun, and the connection it
    // opened is closed on the broker: its exclusive queue is gone (404), where an open connection would hold it (405; research §3).
    [Fact]
    public async Task GetAsync_AfterDispose_ThrowsAndOpensNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var declared = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>())
        {
            Opened = async late =>
            {
                var channel = await late.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
                await using (channel.ConfigureAwait(false))
                {
                    declared.SetResult((await channel.QueueDeclareAsync(cancellationToken: ct).ConfigureAwait(false)).QueueName);
                }

                await disposalStarted.Task.ConfigureAwait(false);
            },
        };
        var opening = connection.GetAsync(ct).AsTask();
        var queue = await declared.Task.WaitAsync(s_timeout, ct);

        var disposing = connection.DisposeAsync().AsTask();
        disposalStarted.SetResult();

        await opening.Invoking(task => task).Should().ThrowAsync<ObjectDisposedException>();
        await disposing.WaitAsync(s_timeout, ct);
        connection.IsOpen.Should().BeFalse();
        var own = await new ConnectionFactory { Uri = new Uri(broker.ConnectionString) }.CreateConnectionAsync(ct);
        await using var ownDisposal = own.ConfigureAwait(false);
        await Eventually.Async(
            async () =>
            {
                var channel = await own.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
                await using (channel.ConfigureAwait(false))
                {
                    await FluentActions.Awaiting(() => channel.QueueDeclarePassiveAsync(queue, ct)).Should()
                        .ThrowAsync<OperationInterruptedException>().Where(exception => exception.ShutdownReason!.ReplyCode == 404).ConfigureAwait(false);
                }
            },
            s_timeout, ct);
    }

    // The first use holds the gate when the disposal starts and two more callers queue behind it; each wakes in turn and throws (research §1).
    [Fact]
    public async Task CallersQueuedBehindTheDisposal_AllThrow()
    {
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>())
        {
            Opened = async _ =>
            {
                entered.SetResult();
                await release.Task.ConfigureAwait(false);
            },
        };
        using var callers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        callers.CancelAfter(TimeSpan.FromSeconds(10));
        var first = connection.GetAsync(callers.Token).AsTask();
        await entered.Task.WaitAsync(s_timeout, ct);

        var disposing = connection.DisposeAsync().AsTask();
        var second = connection.GetAsync(callers.Token).AsTask();
        var third = connection.GetAsync(callers.Token).AsTask();
        release.SetResult();

        // A waiter the disposal of a semaphore drops never completes, not even when its token cancels, so the wait is bounded here too.
        foreach (var caller in new[] { first, second, third })
        {
            await caller.Invoking(task => task.WaitAsync(TimeSpan.FromSeconds(10), ct)).Should().ThrowAsync<ObjectDisposedException>();
        }

        await disposing.WaitAsync(s_timeout, ct);
    }
}
