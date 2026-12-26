using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.OutboxFixtures;

// A running service of the test model as the runtime role, as an app registers it (plan 0027, T35): the course context on PostgreSQL, the
// default pipeline with this assembly's handlers, an outbox in the course context with its relay, and the in-memory transport, which the tests
// read and await through MessagingOperations only. Its outbox store has the probe in front of it. Several hosts on one database are several
// instances of the service, each with its own relay and its own transport.
internal sealed class OutboxHost : IAsyncDisposable
{
    private readonly IHost _host;

    private OutboxHost(string connectionString, TestClock clock, RelayProbe probe)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString),
            KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
            KeyValuePair.Create<string, string?>("Messaging:Service", "courses"),
            KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
            KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),

            // Small batches, so that the relays of two hosts take turns with the rows of one key.
            KeyValuePair.Create<string, string?>("Outbox:BatchSize", "2"),
        ]);
        builder.Services.AddSingleton(clock.TimeProvider);
        builder.Services.AddScoped(_ => new Request());
        builder.Services.AddYafApplication(app => app.AddHandlersFrom<OutboxHost>().UsePipeline(pipeline => pipeline.UseDefaults()));
        Replace<IExecutionContextAccessor>(builder.Services, (provider, entryPoints) =>
            provider.GetRequiredService<Request>().Context ?? entryPoints);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.Services.AddYafIdempotency<CourseContext>();
        builder.AddYafMessaging(messaging => messaging
            .UseOutbox<CourseContext>()
            .PublishEventsFrom(typeof(CourseAnnouncedV1).Assembly)
            .UseTransportFromConfiguration());
        Replace<IOutboxStore>(builder.Services, (_, store) => probe.Watch(store));
        _host = builder.Build();
    }

    public MessagingOperations Messaging => MessagingOperations.For(_host.Services);

    // Starts a host on the database, so that its relay runs.
    public static async Task<OutboxHost> StartAsync(string connectionString, TestClock clock, RelayProbe probe, CancellationToken ct)
    {
        var host = new OutboxHost(connectionString, clock, probe);
        await host._host.StartAsync(ct).ConfigureAwait(true);
        return host;
    }

    // Sends the command as a user of the tenant through the pipeline, in a scope of its own, as an entry point does.
    public Task<Result> SendAsync(TenantId tenant, Action<IIntegrationEventPublisher> publish, CancellationToken ct, bool refuse = false)
        => InScopeAsync(tenant, async services => await services.GetRequiredService<IDispatcher>()
            .SendAsync(new PublishHandler.Command(publish, refuse), ct).ConfigureAwait(true));

    // Runs the read as a user of the tenant on the course context of a scope of its own, as a request of that tenant does.
    public Task<T> ReadAsync<T>(TenantId tenant, Func<CourseContext, Task<T>> read)
        => InScopeAsync(tenant, services => read(services.GetRequiredService<CourseContext>()));

    public Task StopAsync(CancellationToken ct) => _host.StopAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None).ConfigureAwait(true);
        _host.Dispose();
    }

    // Replaces the scoped service, which the YAF registration adds with a factory, by what wrap makes of it.
    private static void Replace<T>(IServiceCollection services, Func<IServiceProvider, T, T> wrap)
        where T : class
    {
        var registered = services.Single(descriptor => descriptor.ServiceType == typeof(T));
        services.Remove(registered);
        services.AddScoped(provider => wrap(provider, (T)registered.ImplementationFactory!(provider)));
    }

    // A scope with the context of a user of the tenant, as a request of that user has.
    private async Task<T> InScopeAsync<T>(TenantId tenant, Func<IServiceProvider, Task<T>> work)
    {
        var scope = _host.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(true))
        {
            scope.ServiceProvider.GetRequiredService<Request>().Context = FakeExecutionContext.ForUser(UserId.New(), tenant);
            return await work(scope.ServiceProvider).ConfigureAwait(true);
        }
    }

    // The context of the scope when a test gives one; otherwise the scope's context is the one its entry point began, as the relay's is.
    private sealed class Request
    {
        public FakeExecutionContext? Context { get; set; }
    }
}
