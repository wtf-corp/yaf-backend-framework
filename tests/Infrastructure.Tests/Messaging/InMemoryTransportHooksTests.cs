using System.Collections.Concurrent;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §6.1 (last paragraph and its amendment of 2026-12-09): the in-memory transport's internal test hooks, which YAF.Testing.Integration
// offers as factory.Messaging; plan 0027, T15, owner's answer to Q10.
public sealed class InMemoryTransportHooksTests
{
    private const string Type = "tests.room-booked.v1";
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly RoomBookedV1 s_event = new("Hall A", 120, RoomKind.Workshop, new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    private readonly IntegrationEventRegistry _registry = new();
    private readonly ConcurrentQueue<IncomingMessage> _received = new();

    public InMemoryTransportHooksTests() => _registry.Register(typeof(RoomBookedV1));

    [Fact]
    public async Task WaitForIdleAsync_ReturnsWhenNothingIsInFlight()
    {
        var transport = Transport();
        var release = new TaskCompletionSource<Settlement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var subscription = transport.Subscribe(Spec(), (_, _) => new ValueTask<Settlement>(release.Task));
        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);

        var idle = transport.WaitForIdleAsync(Ct);
        var wasIdle = idle.IsCompleted;
        release.SetResult(Settlement.Ack);
        await idle.ConfigureAwait(true);

        wasIdle.Should().BeFalse();
        transport.WaitForIdleAsync(Ct).IsCompleted.Should().BeTrue();
    }

    // MessagingOperations.WaitForIdleAsync trusts a backlog only when the transport stayed idle from before it was measured (T42, review F1).
    [Fact]
    public async Task BusyPeriods_CountsEachTimeTheTransportLeavesIdle()
    {
        var transport = Transport();
        await using var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.Ack));
        var before = transport.BusyPeriods;

        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);
        var afterOne = transport.BusyPeriods;
        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        (afterOne - before, transport.BusyPeriods - before).Should().Be((1L, 2L));
    }

    [Fact]
    public async Task RedeliverAsync_DeliversADeadLetterAgain()
    {
        var transport = Transport();
        await using var subscription = transport.Subscribe(Spec(), Record(_ => _received.Count == 1 ? Settlement.DeadLetter("Tests.Poison") : Settlement.Ack));
        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);
        var letter = transport.DeadLetters.Should().ContainSingle().Subject;

        await transport.RedeliverAsync(letter.MessageId!.Value.Value, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Select(message => message.Id).Should().Equal(letter.MessageId.Value.ToString(), letter.MessageId.Value.ToString());
        transport.DeadLetters.Should().BeEmpty();
    }

    // A message handled and acknowledged is handed to the same queue again with the same id, as a broker's duplicate (T42, owner's option (a)
    // of 2026-12-10).
    [Fact]
    public async Task RedeliverAsync_DeliversAnAcknowledgedMessageAgainWithItsId()
    {
        var transport = Transport();
        await using var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.Ack));
        await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);
        var first = _received.Should().ContainSingle().Subject;

        await transport.RedeliverAsync(Guid.Parse(first.Id), Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Select(message => (message.Id, message.Body.ToArray())).Should()
            .BeEquivalentTo([(first.Id, first.Body.ToArray()), (first.Id, first.Body.ToArray())], options => options.WithStrictOrdering());
        transport.DeadLetters.Should().BeEmpty();
    }

    [Fact]
    public async Task RedeliverAsync_UnknownId_Throws()
    {
        var transport = Transport();

        var redeliver = async () => await transport.RedeliverAsync(Guid.Parse("0193b2c4-9999-7000-8000-000000000009"), Ct).ConfigureAwait(true);

        await redeliver.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true);
    }

    [Fact]
    public async Task DeliverAsync_HandsASubscriberTheEnvelopeOfT14WithTheTenantInitiatorAndKeyGiven()
    {
        var transport = Transport();
        var initiator = new PrincipalRef(PrincipalKind.User, UserId.From(Guid.Parse("0192aa00-0000-7000-8000-000000000002")));
        await using var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.Ack));

        await transport.DeliverAsync(s_event, s_tenant, initiator, "hall-a", Ct).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        var message = _received.Should().ContainSingle().Subject;
        new EnvelopeSerializer(_registry).TryRead(message.Body.Span, out var envelope, out _).Should().BeTrue();
        (envelope!.Type, envelope.TenantId, envelope.Initiator, envelope.PartitionKey, envelope.Data, envelope.Source)
            .Should().Be((Type, s_tenant, initiator, "hall-a", (object)s_event, "urn:yaf:conference:catalog"));
        (message.Id, message.Type, message.PartitionKey).Should().Be((envelope.Id.ToString(), Type, "0193b2c4-0000-7000-8000-000000000001:hall-a"));
    }

    // A key orders the messages of one tenant (06 §3.1; plan 0029, Q1): while tenant A's message is handled, tenant B's of the same key is too.
    [Fact]
    public async Task DeliverAsync_OfAKeyTwoTenantsShare_DoesNotWait()
    {
        var transport = Transport();
        var release = new TaskCompletionSource<Settlement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000002"));
        var otherHandled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var subscription = transport.Subscribe(Spec(maxConcurrency: 2, ordered: true), (message, _) =>
        {
            _received.Enqueue(message);
            if (message.PartitionKey!.StartsWith(other.ToString(), StringComparison.Ordinal))
            {
                otherHandled.SetResult();
                return ValueTask.FromResult(Settlement.Ack);
            }

            return new ValueTask<Settlement>(release.Task);
        });

        await transport.DeliverAsync(s_event, s_tenant, null, "hall-a", Ct).ConfigureAwait(true);
        await transport.DeliverAsync(s_event, other, null, "hall-a", Ct).ConfigureAwait(true);
        var handledWhileHeld = await Task.WhenAny(otherHandled.Task, Task.Delay(TimeSpan.FromSeconds(10), Ct)).ConfigureAwait(true) == otherHandled.Task;
        release.SetResult(Settlement.Ack);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        handledWhileHeld.Should().BeTrue();
        _received.Should().HaveCount(2);
    }

    [Fact]
    public async Task DeliverAsync_UnregisteredEventType_ThrowsNamingPublishEventsFrom()
    {
        var transport = Transport(new IntegrationEventRegistry());

        var deliver = async () => await transport.DeliverAsync(s_event, s_tenant, null, null, Ct).ConfigureAwait(true);

        (await deliver.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true)).Which.Message.Should().Contain("PublishEventsFrom");
    }

    [Fact]
    public async Task PublishedEvents_ReturnsThePayloadsOfThatType()
    {
        var transport = Transport();
        await transport.EnsureTopologyAsync(TopologyMode.Provision, Ct).ConfigureAwait(true);
        var envelope = new Envelope(MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000003")), "urn:yaf:conference:catalog", Type,
            new DateTimeOffset(2026, 11, 18, 10, 15, 30, 123, TimeSpan.Zero), s_tenant, CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004")), s_event);
        await transport.PublishAsync(new OutgoingMessage(envelope.Id.ToString(), Type, new EnvelopeSerializer(_registry).Write(envelope)), Ct).ConfigureAwait(true);
        await transport.PublishAsync(new OutgoingMessage("0193b2c4-1111-7000-8000-000000000005", "tests.other.v1", "{}"u8.ToArray()), Ct).ConfigureAwait(true);

        var events = transport.PublishedEvents<RoomBookedV1>();

        events.Should().Equal(s_event);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SubscriptionSpec Spec(int maxConcurrency = 1, bool ordered = false)
        => new("conference.registrations", ["conference.catalog.events"], [Type], maxConcurrency, ordered);

    private InMemoryTransport Transport(IntegrationEventRegistry? registry = null) =>
        new(registry ?? _registry, Options.Create(new MessagingOptions { App = "conference", Service = "catalog" }), new TestClock().TimeProvider);

    private MessageHandler Record(Func<IncomingMessage, Settlement> settle) => (message, _) =>
    {
        _received.Enqueue(message);
        return ValueTask.FromResult(settle(message));
    };
}
