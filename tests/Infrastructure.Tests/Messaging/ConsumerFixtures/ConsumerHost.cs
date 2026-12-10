using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging.ConsumerFixtures;

// A started host of the service conference.registrations with the handlers of this assembly, on the capturing transport (or one without
// DeadLetter over it) and a fake unit of work shared by every scope, with the in-memory inbox unless a test leaves it out.
internal sealed class ConsumerHost : IDisposable
{
    private readonly IHost _host;

    private ConsumerHost(IHost host) => _host = host;

    public CapturingTransport Transport => _host.Services.GetRequiredKeyedService<CapturingTransport>(CapturingTransport.Key);

    public HandlerRuns Runs => _host.Services.GetRequiredService<HandlerRuns>();

    public FakeUnitOfWork UnitOfWork => _host.Services.GetRequiredService<FakeUnitOfWork>();

    public InMemoryInboxStore Inbox => _host.Services.GetRequiredService<InMemoryInboxStore>();

    public IServiceProvider Services => _host.Services;

    // A migrator host adds its worker after the module that calls AddYafMessaging.
    public static async Task<ConsumerHost> StartAsync(CancellationToken ct, bool migrator = false, bool deadLetter = true, bool inbox = true)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            KeyValuePair.Create("Messaging:Transport", (string?)CapturingTransport.Key),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(new HandlerRuns()).AddSingleton<FakeUnitOfWork>()
            .AddSingleton(provider => new InMemoryInboxStore(provider.GetRequiredService<FakeUnitOfWork>()))
            .AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<InMemoryInboxStore>());
        if (inbox)
        {
            builder.Services.AddSingleton<IInboxStore>(provider => provider.GetRequiredService<InMemoryInboxStore>())
                .AddScoped(provider => provider.GetRequiredService<InMemoryInboxStore>().DeadLettersOf(provider));
        }


        // AddHandlersFrom keeps these registrations; created here, the handlers are seen as used (CA1812).
        builder.Services.AddScoped(provider => new WatchSeat(provider.GetRequiredService<HandlerRuns>(), provider.GetRequiredService<IExecutionContextAccessor>()))
            .AddScoped(provider => new CountSeat(provider.GetRequiredService<HandlerRuns>(), provider.GetRequiredService<IExecutionContextAccessor>()));
        builder.Services.AddKeyedSingleton(CapturingTransport.Key, new CapturingTransport())
            .AddKeyedSingleton<IMessageTransport>(CapturingTransport.Key, (provider, key) => deadLetter
                ? provider.GetRequiredKeyedService<CapturingTransport>(key)
                : new NoDeadLetterTransport(provider.GetRequiredKeyedService<CapturingTransport>(key)));
        builder.AddYafMessaging(messaging => messaging.AddHandlersFrom<ConsumerHost>().UseTransportFromConfiguration());
        if (migrator)
        {
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        }

        var host = builder.Build();
        await host.StartAsync(ct).ConfigureAwait(false);
        return new ConsumerHost(host);
    }

    // Hands the runtime the envelope of the event, as a broker would deliver it.
    public ValueTask<Settlement> DeliverAsync(
        SeatReleasedV1 e, TenantId tenant, CorrelationId correlation, PrincipalRef? initiator, CancellationToken ct, int deliveryCount = 1)
    {
        var envelope = new Envelope(MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000021")), "urn:yaf:conference:catalog",
            "conference.catalog.seat-released.v1", new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero), tenant, correlation, e) { Initiator = initiator };
        var body = new EnvelopeSerializer(_host.Services.GetRequiredService<IntegrationEventRegistry>()).Write(envelope);
        return Transport.DeliverAsync(new IncomingMessage(envelope.Id.ToString(), envelope.Type, body, deliveryCount, envelope.Time), ct);
    }

    public void Dispose() => _host.Dispose();
}
