using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Infrastructure;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §6.1 (column In-memory, last paragraph): a real implementation of the contract, with delivery count, retry, a dead-letter list and
// topology, isolated per instance; plan 0027, T15.
public sealed class InMemoryTransportTests
{
    private const string Topic = "conference.catalog.events";
    private const string Type = "tests.room-booked.v1";
    private static readonly OutgoingMessage s_message = new("0193b2c4-1111-7000-8000-000000000003", Type, "{}"u8.ToArray());

    private readonly ConcurrentQueue<IncomingMessage> _received = new();

    [Fact]
    public async Task Publish_ReachesASubscriberOfTheTopicAndType()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var other = new ConcurrentQueue<IncomingMessage>();
        await using var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.Ack));
        await using var otherType = transport.Subscribe(Spec("tests.other.v1"), (message, _) =>
        {
            other.Enqueue(message);
            return ValueTask.FromResult(Settlement.Ack);
        });

        await transport.PublishAsync(s_message, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Select(message => (message.Id, message.Type, message.DeliveryCount)).Should().Equal((s_message.Id, Type, 1));
        other.Should().BeEmpty();
    }

    [Fact]
    public async Task HandlerThatAsksForRetry_GetsTheMessageAgainWithAHigherDeliveryCount()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record(message => message.DeliveryCount == 1 ? Settlement.Retry : Settlement.Ack));

        await transport.PublishAsync(s_message, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Select(message => message.DeliveryCount).Should().Equal(1, 2);
        transport.DeadLetters.Should().BeEmpty();
    }

    [Fact]
    public async Task HandlerThatThrows_GetsTheMessageAgain()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(),
            Record(message => message.DeliveryCount == 1 ? throw new InvalidOperationException("handler failed") : Settlement.Ack));

        await transport.PublishAsync(s_message, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Select(message => message.DeliveryCount).Should().Equal(1, 2);
    }

    [Fact]
    public async Task AfterMaxDeliveries_TheMessageIsInDeadLetters()
    {
        var transport = await ProvisionedAsync(maxDeliveries: 3).ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.Retry));

        await transport.PublishAsync(s_message, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Select(message => message.DeliveryCount).Should().Equal(1, 2, 3);
        transport.DeadLetters.Select(letter => (letter.Consumer, letter.Type, letter.DeliveryCount, letter.Reason))
            .Should().Equal(("conference.registrations", Type, 3, "Messaging:InMemory:MaxDeliveries"));
    }

    [Fact]
    public async Task DeadLetterSettlement_GoesThereAtOnce()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.DeadLetter("Input.InvalidCharacters")));

        await transport.PublishAsync(s_message, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Should().ContainSingle();
        transport.DeadLetters.Select(letter => (letter.DeliveryCount, letter.Reason)).Should().Equal((1, "Input.InvalidCharacters"));
    }

    // 18 §2 item (ii): a subscription's disposal returns only after its last settlement is recorded (#1427). The recording of the dead
    // letter is held open through the transport's test callback; while it is held, the disposal must not have returned.
    [Fact]
    public async Task Dispose_ReturnsAfterTheLastSettlementIsRecorded()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recording = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        transport.BeforeDeadLetterRecorded = () =>
        {
            recording.TrySetResult();
            release.Wait(Ct);
        };
        var subscription = transport.Subscribe(Spec(), async (_, _) =>
        {
            started.TrySetResult();
            await stop.Task.ConfigureAwait(false);
            return Settlement.DeadLetter("Tests.Stopped");
        });
        await transport.PublishAsync(s_message, Ct).ConfigureAwait(true);
        await started.Task.WaitAsync(Ct).ConfigureAwait(true);

        var disposing = subscription.DisposeAsync().AsTask();
        stop.SetResult();
        await recording.Task.WaitAsync(Ct).ConfigureAwait(true);
        var returnedWhileHeld = disposing.IsCompleted;
        var atReturn = disposing.ContinueWith(
            _ => (transport.DeadLetters.Count, Idle: transport.WaitForIdleAsync(Ct).IsCompleted), Ct, TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        release.Set();

        (returnedWhileHeld, await atReturn.WaitAsync(Ct).ConfigureAwait(true)).Should().Be((false, (1, true)));
    }

    [Fact]
    public async Task TwoInstances_ShareNothing()
    {
        var first = await ProvisionedAsync().ConfigureAwait(true);
        var second = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = second.Subscribe(Spec(), Record(_ => Settlement.Ack));

        await first.PublishAsync(s_message, Ct).ConfigureAwait(true);
        await second.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Should().BeEmpty();
        (first.Published.Count, second.Published.Count).Should().Be((1, 0));
    }

    [Fact]
    public async Task Validate_ReportsAMissingTopic()
    {
        var transport = Transport();
        await using var subscription = transport.Subscribe(Spec(topic: "conference.billing.events"), Record(_ => Settlement.Ack));

        var report = await transport.EnsureTopologyAsync(TopologyMode.Validate, Ct).ConfigureAwait(true);

        report.Missing.Should().BeEquivalentTo(Topic, "conference.billing.events");
    }

    [Fact]
    public async Task Provision_CreatesIt()
    {
        var transport = Transport();
        await using var subscription = transport.Subscribe(Spec(topic: "conference.billing.events"), Record(_ => Settlement.Ack));

        await transport.EnsureTopologyAsync(TopologyMode.Provision, Ct).ConfigureAwait(true);

        (await transport.EnsureTopologyAsync(TopologyMode.Validate, Ct).ConfigureAwait(true)).IsComplete.Should().BeTrue();
    }

    [Fact]
    public async Task Publish_ToATopicThatIsMissing_ThrowsNamingIt()
    {
        var transport = Transport();

        var publish = async () => await transport.PublishAsync(s_message, Ct).ConfigureAwait(true);

        (await publish.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true)).Which.Message.Should().Contain(Topic);
    }

    [Fact]
    public void Capabilities_AreBatchingAndDeadLetter()
    {
        var transport = Transport();

        (transport.Name, transport.Capabilities).Should().Be(("inmemory", TransportCapabilities.Ordering | TransportCapabilities.Deduplication | TransportCapabilities.NativeDelay | TransportCapabilities.LongDelay | TransportCapabilities.Batching | TransportCapabilities.DeadLetter));
    }

    [Fact]
    public void AddYafMessaging_RegistersItUnderTheKeyInMemory()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create("Messaging:App", (string?)"conference")]);
        builder.Services.AddYafInfrastructure();
        builder.AddYafMessaging(_ => { });
        using var host = builder.Build();

        host.Services.GetRequiredKeyedService<IMessageTransport>("InMemory").Should().BeOfType<InMemoryTransport>()
            .And.BeSameAs(host.Services.GetRequiredKeyedService<IMessageTransport>("InMemory"));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SubscriptionSpec Spec(string type = Type, string topic = Topic) => new("conference.registrations", [topic], [type], 1, false);

    private static InMemoryTransport Transport(int maxDeliveries = 5)
    {
        var options = new MessagingOptions { App = "conference", Service = "catalog" };
        options.InMemory.MaxDeliveries = maxDeliveries;
        return new InMemoryTransport(new IntegrationEventRegistry(), Options.Create(options), new TestClock().TimeProvider);
    }

    private static async Task<InMemoryTransport> ProvisionedAsync(int maxDeliveries = 5)
    {
        var transport = Transport(maxDeliveries);
        await transport.EnsureTopologyAsync(TopologyMode.Provision, Ct).ConfigureAwait(true);
        return transport;
    }

    private MessageHandler Record(Func<IncomingMessage, Settlement> settle) => (message, _) =>
    {
        _received.Enqueue(message);
        return ValueTask.FromResult(settle(message));
    };
}
