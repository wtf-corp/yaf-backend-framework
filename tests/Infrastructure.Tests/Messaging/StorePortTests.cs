using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Outbox;

namespace Infrastructure.Tests.Messaging;

// 06 §3, §3.1, §4 and §6; plan 0027, T12. The ports between the messaging engines and the stores: an outbox row keeps its envelope and the
// keys the claim and the transport need, a claim names its holder, batch and duration, and the backlog's lag is the oldest open row's age.
public sealed class StorePortTests
{
    private const string Envelope = """{"specversion":"1.0","type":"conference.catalog.session-published.v1"}""";
    private static readonly DateTimeOffset s_now = new(2026, 12, 9, 10, 15, 30, TimeSpan.Zero);

    [Fact]
    public void OutboxMessage_KeepsTheEnvelopeAndItsKeys()
    {
        var id = MessageId.New();
        var tenant = TenantId.New();

        var message = new OutboxMessage(id, tenant, "conference.catalog.session-published.v1", Envelope, s_now)
        {
            PartitionKey = "session-1",
            DeduplicationId = "dedup-1",
            NotBefore = s_now.AddMinutes(5),
        };

        message.Id.Should().Be(id);
        message.TenantId.Should().Be(tenant);
        message.Type.Should().Be("conference.catalog.session-published.v1");
        message.Envelope.Should().Be(Envelope);
        message.CreatedAt.Should().Be(s_now);
        message.PartitionKey.Should().Be("session-1");
        message.DeduplicationId.Should().Be("dedup-1");
        message.NotBefore.Should().Be(s_now.AddMinutes(5));
        message.Attempts.Should().Be(0);
    }

    [Fact]
    public void OutboxMessage_WithoutNotBefore_IsDueWhenCreated()
    {
        var message = new OutboxMessage(MessageId.New(), TenantId.New(), "conference.catalog.session-published.v1", Envelope, s_now);

        message.NotBefore.Should().Be(s_now);
    }

    [Theory]
    [InlineData("", Envelope)]
    [InlineData("conference.catalog.session-published.v1", "")]
    public void OutboxMessage_RequiresATypeAndAnEnvelope(string type, string envelope)
    {
        var create = () => new OutboxMessage(MessageId.New(), TenantId.New(), type, envelope, s_now);

        create.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("", 100, 30)]
    [InlineData("relay-1", 0, 30)]
    [InlineData("relay-1", 100, 0)]
    public void OutboxClaim_RequiresAHolderABatchAndADuration(string holder, int batchSize, int durationSeconds)
    {
        var create = () => new OutboxClaim(holder, batchSize, TimeSpan.FromSeconds(durationSeconds));

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void OutboxClaim_ByDefault_SkipsPastNoParkedType()
    {
        var claim = new OutboxClaim("relay-1", 100, TimeSpan.FromSeconds(30));

        claim.Holder.Should().Be("relay-1");
        claim.BatchSize.Should().Be(100);
        claim.Duration.Should().Be(TimeSpan.FromSeconds(30));
        claim.SkipAndContinueTypes.Should().BeEmpty();
    }

    [Fact]
    public void OutboxBacklog_Lag_IsZeroWithoutAnUnpublishedRow()
    {
        var backlog = new OutboxBacklog(pending: 0, parked: 0, oldestUnpublishedAt: null);

        backlog.Lag(s_now).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void OutboxBacklog_Lag_IsTheAgeOfTheOldestUnpublishedRow()
    {
        var backlog = new OutboxBacklog(pending: 3, parked: 1, oldestUnpublishedAt: s_now.AddSeconds(-42));

        backlog.Lag(s_now).Should().Be(TimeSpan.FromSeconds(42));
        backlog.Pending.Should().Be(3);
        backlog.Parked.Should().Be(1);
    }

    [Fact]
    public void DeadLetteredMessage_OfAnUnreadableEnvelope_HasNoIdTypeOrTenant()
    {
        var dead = new DeadLetteredMessage("conference.registrations", "Envelope.Unreadable", "not json"u8.ToArray(), 3, s_now);

        dead.MessageId.Should().BeNull();
        dead.Type.Should().BeNull();
        dead.TenantId.Should().BeNull();
        dead.Envelope.ToArray().Should().Equal("not json"u8.ToArray());
        dead.DeliveryCount.Should().Be(3);
        dead.DeadAt.Should().Be(s_now);
    }

    [Theory]
    [InlineData("", "Envelope.Unreadable", 1)]
    [InlineData("conference.registrations", "", 1)]
    [InlineData("conference.registrations", "Envelope.Unreadable", 0)]
    public void DeadLetteredMessage_RequiresAConsumerAReasonAndADelivery(string consumer, string reason, int deliveryCount)
    {
        var create = () => new DeadLetteredMessage(consumer, reason, "{}"u8.ToArray(), deliveryCount, s_now);

        create.Should().Throw<ArgumentException>();
    }
}
