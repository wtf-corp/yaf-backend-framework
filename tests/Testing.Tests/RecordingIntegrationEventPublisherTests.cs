using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using YAF.Application.Messaging;
using YAF.Core.Messaging;
using YAF.Testing;

namespace Testing.Tests;

public sealed class RecordingIntegrationEventPublisherTests
{
    [Fact]
    public void Publish_IsRecordedWithItsOptions()
    {
        var publisher = new RecordingIntegrationEventPublisher();
        var first = new BoothOpenedV1("hall-a");
        var second = new BoothClosedV1("hall-b");
        var options = new PublishOptions(PartitionKey: "hall-b", NotBefore: DateTimeOffset.UnixEpoch, DeduplicationId: "dedup-1");

        publisher.Publish(first);
        publisher.Publish(second, options);

        publisher.Published().Should().HaveCount(2);
        publisher.Published()[0].Event.Should().BeSameAs(first);
        publisher.Published()[0].Options.Should().BeNull();
        publisher.Published()[1].Event.Should().BeSameAs(second);
        publisher.Published()[1].Options.Should().BeSameAs(options);
    }

    [Fact]
    public void Published_OfT_FiltersByType()
    {
        var publisher = new RecordingIntegrationEventPublisher();
        var opened = new BoothOpenedV1("hall-a");
        var closed = new BoothClosedV1("hall-a");
        var reopened = new BoothOpenedV1("hall-c");

        publisher.Publish(opened);
        publisher.Publish(closed);
        publisher.Publish(reopened);

        publisher.Published<BoothOpenedV1>().Should().Equal(opened, reopened);
        publisher.Published<BoothClosedV1>().Should().Equal(closed);
    }

    [Fact]
    public void Publish_Null_Throws()
    {
        var publisher = new RecordingIntegrationEventPublisher();

        publisher.Invoking(p => p.Publish<BoothOpenedV1>(null!)).Should().ThrowExactly<ArgumentNullException>();
        publisher.Published().Should().BeEmpty();
    }

    [Fact]
    public void Constructed_InProduction_Throws()
    {
        FluentActions.Invoking(() => new RecordingIntegrationEventPublisher(new Environment(Environments.Production)))
            .Should().ThrowExactly<InvalidOperationException>();
        FluentActions.Invoking(() => new RecordingIntegrationEventPublisher(new Environment(Environments.Development)))
            .Should().NotThrow();
    }

    [IntegrationEvent("testing.booth-opened", 1)]
    private sealed record BoothOpenedV1(string Hall) : IIntegrationEvent;

    [IntegrationEvent("testing.booth-closed", 1)]
    private sealed record BoothClosedV1(string Hall) : IIntegrationEvent;

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Testing.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
