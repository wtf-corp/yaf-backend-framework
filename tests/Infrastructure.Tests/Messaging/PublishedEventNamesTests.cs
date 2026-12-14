using System.Reflection;
using System.Reflection.Emit;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Messaging;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §6 (topology model); 18 §2 item (i); plan 0028, T5, deviation 7 (Q9). The relay publishes to <Messaging:App>.<Messaging:Service>.events
// and a consumer binds to the topic of the wire name's first two segments, so a host that publishes a type named under another service logs
// 5013 at start, naming the wire name and both topics. Nothing is refused.
public sealed class PublishedEventNamesTests
{
    [Fact]
    public async Task TypeNamedUnderAnotherService_IsLoggedAtStart()
    {
        var builder = Builder(outbox: true);
        builder.AddYafMessaging(messaging => messaging.PublishEventsFrom(EventAssembly("conference.registrations.seat-held")).UseTransportFromConfiguration());

        var logs = await StartAsync(builder).ConfigureAwait(true);

        logs.Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.PublishedEventOffTopic)
            .Which.Should().Match<FakeLogRecord>(record => record.Level == LogLevel.Warning
                && record.Message.Contains("conference.registrations.seat-held.v1", StringComparison.Ordinal)
                && record.Message.Contains("conference.catalog.events", StringComparison.Ordinal)
                && record.Message.Contains("conference.registrations.events", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TypeNamedUnderItsService_IsNotLogged()
    {
        var builder = Builder(outbox: true);
        builder.AddYafMessaging(messaging => messaging.PublishEventsFrom(EventAssembly("conference.catalog.seat-held")).UseTransportFromConfiguration());

        var logs = await StartAsync(builder).ConfigureAwait(true);

        logs.Should().NotContain(record => record.Id.Id == TelemetryCatalog.PublishedEventOffTopic);
    }

    // The handlers of this assembly handle types named under conference.catalog and tests; a host of conference.registrations consumes them.
    [Fact]
    public async Task TypeTheHostHandles_IsNotLogged()
    {
        var builder = Builder(outbox: true, service: "registrations");
        builder.AddYafMessaging(messaging => messaging.AddHandlersFrom<ConsumerHost>().UseTransportFromConfiguration());

        var logs = await StartAsync(builder).ConfigureAwait(true);

        logs.Should().NotContain(record => record.Id.Id == TelemetryCatalog.PublishedEventOffTopic);
    }

    [Fact]
    public async Task HostWithoutAnOutbox_LogsNothing()
    {
        var builder = Builder(outbox: false);
        builder.AddYafMessaging(messaging => messaging.PublishEventsFrom(EventAssembly("conference.registrations.seat-held")).UseTransportFromConfiguration());

        var logs = await StartAsync(builder).ConfigureAwait(true);

        logs.Should().NotContain(record => record.Id.Id == TelemetryCatalog.PublishedEventOffTopic);
    }

    [Fact]
    public async Task MigratorHost_LogsNothing()
    {
        var builder = Builder(outbox: true);
        builder.AddYafMessaging(messaging => messaging.PublishEventsFrom(EventAssembly("conference.registrations.seat-held")).UseTransportFromConfiguration());
        builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));

        var logs = await StartAsync(builder).ConfigureAwait(true);

        logs.Should().NotContain(record => record.Id.Id == TelemetryCatalog.PublishedEventOffTopic);
    }

    // The section's validation reports the value by key; this check neither logs nor fails (item 35 of plan 0030).
    [Fact]
    public async Task UnconvertibleMessagingValue_LogsNothing()
    {
        var builder = Builder(outbox: true);
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create("Messaging:MaxConcurrency", (string?)"eight")]);
        builder.AddYafMessaging(messaging => messaging.PublishEventsFrom(EventAssembly("conference.registrations.seat-held")).UseTransportFromConfiguration());
        using var host = builder.Build();

        var result = await host.Services.GetServices<IStartupCheck>().OfType<PublishedEventNames>().Single()
            .RunAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        result.IsSuccess.Should().BeTrue();
        host.Services.GetFakeLogCollector().GetSnapshot().Should().NotContain(record => record.Id.Id == TelemetryCatalog.PublishedEventOffTopic);
    }

    // Starts and stops the host; returns what it logged.
    private static async Task<IReadOnlyList<FakeLogRecord>> StartAsync(HostApplicationBuilder builder)
    {
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        await host.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return host.Services.GetFakeLogCollector().GetSnapshot();
    }

    // A host of the service conference.<service> with an inbox and, when asked, an outbox, in Development. The relay of the outbox registers
    // its heartbeat when it starts, so the host has the registry that AddYafInfrastructure would register (#1615).
    private static HostApplicationBuilder Builder(bool outbox, string service = "catalog")
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)service),
            KeyValuePair.Create("Messaging:Transport", (string?)InMemoryTransport.Key),
            KeyValuePair.Create("Messaging:Topology", (string?)"Provision"),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(TimeProvider.System));
        var inbox = new InMemoryInboxStore(new FakeUnitOfWork());
        builder.Services.AddSingleton<IUnitOfWork>(inbox).AddSingleton<IInboxStore>(inbox).AddScoped(inbox.DeadLettersOf);
        if (outbox)
        {
            builder.Services.AddSingleton<IOutboxStore>(new InMemoryOutboxStore(TimeProvider.System));
        }

        return builder;
    }

    // A contracts assembly with one integration event type of the given name, version 1.
    private static Assembly EventAssembly(string name)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("PublishedEventNamesContracts"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("PublishedEventNamesContracts");
        var type = module.DefineType("Contracts.SeatHeldV1", TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [typeof(IIntegrationEvent)]);
        type.SetCustomAttribute(new CustomAttributeBuilder(typeof(IntegrationEventAttribute).GetConstructor([typeof(string), typeof(int)])!, [name, 1]));
        type.DefineDefaultConstructor(MethodAttributes.Public);
        return type.CreateType().Assembly;
    }
}
