using System.Reflection;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace Application.Tests.Messaging;

public sealed class MessagingContractsTests
{
    [Fact]
    public void Poison_HasTheCodeCoreMessagingPoison()
    {
        var descriptor = MessagingErrors.Poison;

        descriptor.Code.Should().Be("core.messaging.poison");
        descriptor.Kind.Should().Be(ErrorKind.Failure);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ConsumerAttribute_BlankName_Throws(string name)
    {
        var create = () => new ConsumerAttribute(name);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void ConsumerAttribute_NullName_Throws()
    {
        var create = () => new ConsumerAttribute(null!);

        create.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void ConsumerAttribute_KeepsItsName() =>
        new ConsumerAttribute("catalog.reserve-seat").Name.Should().Be("catalog.reserve-seat");

    [Fact]
    public void ConsumerAttribute_Usage_IsClasses()
    {
        var usage = typeof(ConsumerAttribute).GetCustomAttribute<AttributeUsageAttribute>();

        usage.Should().NotBeNull();
        usage!.ValidOn.Should().Be(AttributeTargets.Class);
        usage.AllowMultiple.Should().BeFalse();
        usage.Inherited.Should().BeFalse();
    }

    [Fact]
    public void PublishOptions_DefaultsAreNull()
    {
        var options = new PublishOptions();

        options.PartitionKey.Should().BeNull();
        options.NotBefore.Should().BeNull();
        options.DeduplicationId.Should().BeNull();
    }

    [Fact]
    public void MessageContext_KeepsItsValues()
    {
        var messageId = MessageId.New();
        var enqueuedAt = new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero);

        var context = new MessageContext(messageId, "conference.catalog.session-published.v1", "registrations.session-summary", 2, enqueuedAt, "session-1");

        context.MessageId.Should().Be(messageId);
        context.Type.Should().Be("conference.catalog.session-published.v1");
        context.Consumer.Should().Be("registrations.session-summary");
        context.DeliveryCount.Should().Be(2);
        context.EnqueuedAt.Should().Be(enqueuedAt);
        context.PartitionKey.Should().Be("session-1");
    }
}
