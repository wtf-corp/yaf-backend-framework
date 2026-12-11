using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Messaging;
using YAF.Application.UnitOfWork;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §3, §4; #1542. A host publishes through its outbox, so one without an outbox has no publisher: a service that only consumes starts with
// its container validated, as in Development, and a service that injects the publisher there is refused at the build.
public sealed class PublisherRegistrationTests
{
    [Fact]
    public async Task HostWithAnInboxOnly_Starts()
    {
        var builder = Builder();
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        host.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IIntegrationEventPublisher)).Should().BeFalse();
        await host.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    [Fact]
    public void HostWithoutAnOutbox_RefusesAServiceThatInjectsThePublisher()
    {
        var builder = Builder();
        builder.Services.AddScoped<Announcer>();
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());

        var build = () => builder.Build();

        build.Should().Throw<AggregateException>().Which.InnerExceptions.Should().ContainSingle()
            .Which.Message.Should().Contain(typeof(Announcer).FullName).And.Contain(typeof(IIntegrationEventPublisher).FullName);
    }

    [Fact]
    public void HostWithAnOutbox_ResolvesThePublisher()
    {
        var builder = Builder();
        // Created here, the class is seen as used (CA1812).
        builder.Services.AddScoped(provider => new Announcer(provider.GetRequiredService<IIntegrationEventPublisher>()));
        builder.AddYafMessaging(UseOutbox);

        using var host = builder.Build();

        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Announcer>().Publisher.Should().BeOfType<OutboxPublisher>();
    }

    [Fact]
    public void OutboxOfALaterCall_RegistersThePublisherOnce()
    {
        var builder = Builder();
        builder.AddYafMessaging(_ => { });
        builder.AddYafMessaging(UseOutbox);

        builder.AddYafMessaging(_ => { });

        builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IIntegrationEventPublisher))
            .Should().ContainSingle().Which.ImplementationType.Should().Be<OutboxPublisher>();
    }

    [Fact]
    public void PublisherRegisteredBefore_IsKept()
    {
        var publisher = new RecordingIntegrationEventPublisher();
        var builder = Builder();
        builder.Services.AddSingleton<IIntegrationEventPublisher>(publisher).AddScoped<IOutboxStore, RecordingOutboxStore>();
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());

        using var host = builder.Build();

        host.Services.GetServices<IIntegrationEventPublisher>().Should().ContainSingle().Which.Should().BeSameAs(publisher);
    }

    // A host of the service conference.registrations with an inbox and no outbox, whose container is validated when it is built.
    private static HostApplicationBuilder Builder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            KeyValuePair.Create("Messaging:Transport", (string?)InMemoryTransport.Key),
            KeyValuePair.Create("Messaging:Topology", (string?)"Provision"),
        ]);
        builder.Services.AddYafApplication(_ => { });
        var inbox = new InMemoryInboxStore(new FakeUnitOfWork());
        builder.Services.AddSingleton<IUnitOfWork>(inbox).AddSingleton<IInboxStore>(inbox).AddScoped(inbox.DeadLettersOf);
        return builder;
    }

    // Stands for UseOutbox of YAF.Persistence.EfCore, which registers the store inside the callback.
    private static void UseOutbox(YafMessagingBuilder messaging) =>
        messaging.UseTransportFromConfiguration().Services.AddScoped<IOutboxStore, RecordingOutboxStore>();

    // Stands for a handler that publishes.
    private sealed class Announcer(IIntegrationEventPublisher publisher)
    {
        public IIntegrationEventPublisher Publisher => publisher;
    }
}
