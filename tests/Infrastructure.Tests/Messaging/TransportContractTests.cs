using YAF.Infrastructure.Messaging.Transports;

namespace Infrastructure.Tests.Messaging;

// 06 §6 (transport abstraction); plan 0027, T10. The contract every transport implements: the capability flags keep the values 06 writes,
// a settlement says what to do with a message, and the message, subscription and topology types hold what 06 lists.
public sealed class TransportContractTests
{
    private static readonly byte[] s_body = [0x7B, 0x7D];

    [Fact]
    public void Capabilities_HaveTheFlagValuesOf06()
    {
        var values = Enum.GetValues<TransportCapabilities>().Select(flag => (flag.ToString(), (int)flag));

        values.Should().Equal(
            ("None", 0), ("Ordering", 1), ("Deduplication", 2), ("NativeDelay", 4), ("LongDelay", 8), ("Batching", 16), ("DeadLetter", 32),
            ("Sessions", 64));
    }

    [Fact]
    public void Settlement_DeadLetter_KeepsItsReason()
    {
        var settlement = Settlement.DeadLetter("Input.InvalidCharacters");

        settlement.Kind.Should().Be(SettlementKind.DeadLetter);
        settlement.Reason.Should().Be("Input.InvalidCharacters");
    }

    [Fact]
    public void Settlement_Default_IsAck()
    {
        var settlement = default(Settlement);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        settlement.Reason.Should().BeNull();
    }

    [Theory]
    [InlineData("", "conference.catalog.session-published.v1", 2)]
    [InlineData("0193b2c4-0000-7000-8000-000000000001", "", 2)]
    [InlineData("0193b2c4-0000-7000-8000-000000000001", "conference.catalog.session-published.v1", 0)]
    public void OutgoingMessage_RequiresIdTypeAndBody(string id, string type, int bodyLength)
    {
        var create = () => new OutgoingMessage(id, type, s_body.AsMemory(0, bodyLength));

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SubscriptionSpec_OrderedWithoutConcurrencyOne_IsAllowedPerKey()
    {
        var spec = new SubscriptionSpec("conference.registrations", ["conference.catalog.events"], ["conference.catalog.session-published.v1"], 8, ordered: true);

        spec.Ordered.Should().BeTrue();
        spec.MaxConcurrency.Should().Be(8);
    }

    [Fact]
    public void TopologyReport_WithMissing_IsNotComplete()
    {
        var report = new TopologyReport(["conference.catalog.events"]);

        report.IsComplete.Should().BeFalse();
        report.Missing.Should().Equal("conference.catalog.events");
    }
}
