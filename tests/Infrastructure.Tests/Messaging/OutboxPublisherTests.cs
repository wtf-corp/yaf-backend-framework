using System.Text.Json.Nodes;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §3 (Publish adds a row with the full envelope through the unit of work, and throws outside one); 04 §6; research §4 (ids of one unit of
// work sort in publish order); plan 0027, T16.
public sealed class OutboxPublisherTests : IDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("0192aa00-0000-7000-8000-000000000002"));
    private static readonly RoomBookedV1 s_event = new("Hall A", 120, RoomKind.Workshop, new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    private readonly RecordingOutboxStore _store = new();
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 18, 10, 15, 30, 123, TimeSpan.Zero));
    private ServiceProvider? _provider;
    private IServiceScope? _scope;

    public void Dispose()
    {
        _scope?.Dispose();
        _provider?.Dispose();
    }

    [Fact]
    public void Publish_AddsARowWithTheFullEnvelope()
    {
        var context = FakeExecutionContext.ForUser(s_user, s_tenant);

        Publisher(context).Publish(s_event);

        var row = _store.Added.Should().ContainSingle().Subject;
        (row.TenantId, row.Type, row.CreatedAt, row.NotBefore, row.Attempts)
            .Should().Be((s_tenant, "tests.room-booked.v1", _clock.Now, _clock.Now, 0));
        var envelope = JsonNode.Parse(row.Envelope)!.AsObject();
        (envelope["id"]!.GetValue<string>(), envelope["type"]!.GetValue<string>(), envelope["source"]!.GetValue<string>())
            .Should().Be((row.Id.ToString(), "tests.room-booked.v1", "urn:yaf:conference:catalog"));
        (envelope["yaftenant"]!.GetValue<string>(), envelope["yafinitiator"]!.GetValue<string>(), envelope["yafcorrelation"]!.GetValue<string>())
            .Should().Be((s_tenant.ToString(), $"user:{s_user}", context.CorrelationId.ToString()));
        envelope["data"]!["room"]!.GetValue<string>().Should().Be("Hall A");
    }

    [Fact]
    public void Publish_UnregisteredType_ThrowsNamingPublishEventsFrom()
    {
        var publish = () => Publisher(FakeExecutionContext.ForUser(s_user, s_tenant), register: false).Publish(s_event);

        publish.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("PublishEventsFrom");
        _store.Added.Should().BeEmpty();
    }

    [Fact]
    public void Publish_PassesPartitionKeyNotBeforeAndDeduplicationId()
    {
        var notBefore = _clock.Now.AddMinutes(5);

        Publisher(FakeExecutionContext.ForUser(s_user, s_tenant)).Publish(s_event, new PublishOptions("hall-a", notBefore, "booking-7"));

        var row = _store.Added.Should().ContainSingle().Subject;
        (row.PartitionKey, row.NotBefore, row.DeduplicationId).Should().Be(("hall-a", notBefore, "booking-7"));
        JsonNode.Parse(row.Envelope)!["yafpartition"]!.GetValue<string>().Should().Be("hall-a");
    }

    // The clock does not move: Guid.CreateVersion7 alone would order the two ids at random (research §4).
    [Fact]
    public void Publish_Twice_InOneScope_GivesIncreasingIds()
    {
        var publisher = Publisher(FakeExecutionContext.ForUser(s_user, s_tenant));

        publisher.Publish(s_event);
        publisher.Publish(s_event);

        _store.Added.Select(row => row.Id.ToString()).Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void Publish_WithoutAnExecutionContext_Throws()
    {
        var publish = () => Publisher(accessor: null).Publish(s_event);

        publish.Should().Throw<MissingExecutionContextException>();
        _store.Added.Should().BeEmpty();
    }

    [Fact]
    public void Publish_OutsideAUnitOfWork_SurfacesTheStoresException()
    {
        _store.InUnitOfWork = false;

        var publish = () => Publisher(FakeExecutionContext.ForUser(s_user, s_tenant)).Publish(s_event);

        publish.Should().Throw<InvalidOperationException>().WithMessage("No unit of work*");
    }

    // The publisher as a host resolves it in a scope: the registrations of AddYafMessaging, the store and the scope's execution context. Without
    // an accessor the scope is AddYafApplication's, which no entry point began.
    private IIntegrationEventPublisher Publisher(IExecutionContextAccessor? accessor, bool register = true)
    {
        var services = new ServiceCollection();
        var registry = MessagingRegistration.Add(services);
        if (register)
        {
            registry.Register(typeof(RoomBookedV1));
        }

        services.Configure<MessagingOptions>(options => (options.App, options.Service, options.Transport) = ("conference", "catalog", "InMemory"));
        services.AddSingleton(_clock.TimeProvider);
        services.AddSingleton<IOutboxStore>(_store);
        OutboxEngineRegistration.AddPublisher(services);
        if (accessor is null)
        {
            services.AddYafApplication(_ => { });
        }
        else
        {
            services.AddScoped(_ => accessor);
        }

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        return _scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();
    }
}
