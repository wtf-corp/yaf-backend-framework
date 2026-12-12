using IntegrationTestApp;
using IntegrationTestApp.Notes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// factory.Messaging and MessagingOperations.For over the test app, which publishes NoteAdded through its outbox and consumes it with
// testapp.store-note, which stores the note (15 §3.2; plan 0027, T42). Each Docker test starts a factory of its own.
public sealed class FactoryMessagingTests
{
    private const string Consumer = "testapp.store-note";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Published_ListsWhatARequestPublished_AfterWaitForIdle()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var id = Guid.CreateVersion7();

        await AddNoteAsync(app, app.NewTenant(), id).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).ConfigureAwait(true);

        app.Messaging.Published<NoteAdded>().Should().Equal(new NoteAdded(id));
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task WaitForIdleAsync_CoversTheRelayAndTheHandlers()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var id = Guid.CreateVersion7();

        await AddNoteAsync(app, tenant, id).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).ConfigureAwait(true);

        // No poll and no move of the clock: the relay has published the row and the consumer has stored the note.
        var (notes, unpublished, _) = await ReadAsync(app, tenant, id).ConfigureAwait(true);
        (notes.Count, unpublished).Should().Be((1, 0));
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task DeliverAsync_RunsTheHostsHandlerUnderTheGivenTenantAndInitiator()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var initiator = UserId.New();
        var id = Guid.CreateVersion7();

        await app.Messaging.DeliverAsync(new NoteAdded(id), tenant, new PrincipalRef(PrincipalKind.User, initiator), ct: Ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).ConfigureAwait(true);

        var (notes, _, _) = await ReadAsync(app, tenant, id).ConfigureAwait(true);
        notes.Should().ContainSingle().Which.Should().Be((tenant.Value, initiator.Value));
        (await ReadAsync(app, app.NewTenant(), id).ConfigureAwait(true)).Notes.Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task RedeliverAsync_DeliversAgain_AndTheInboxSkipsIt()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var id = Guid.CreateVersion7();
        await app.Messaging.DeliverAsync(new NoteAdded(id), tenant, ct: Ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).ConfigureAwait(true);
        var messageId = (await ReadAsync(app, tenant, id).ConfigureAwait(true)).Handled.Should().ContainSingle().Subject;

        await app.Messaging.RedeliverAsync(MessageId.From(messageId), Ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).ConfigureAwait(true);

        // Handled again, the note would be added twice and fail on its key until the message is dead-lettered.
        var (notes, _, handled) = await ReadAsync(app, tenant, id).ConfigureAwait(true);
        (notes.Count, handled.Count).Should().Be((1, 1));
        app.Messaging.DeadLetters.Should().BeEmpty();
        app.Metrics.GetMeasurements<long>(TelemetryCatalog.InboxDuplicatesMetric).Sum(measurement => measurement.Value).Should().Be(1);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task DeadLetters_ListsAPoisonMessage()
    {
        using var app = await StartAsync().ConfigureAwait(true);

        await app.Messaging.DeliverAsync(new NoteAdded(Guid.CreateVersion7()), TenantId.From(Guid.Empty), ct: Ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(Ct).ConfigureAwait(true);

        var letter = app.Messaging.DeadLetters.Should().ContainSingle().Subject;
        (letter.Type, letter.Consumer, letter.DeliveryCount).Should().Be(("testapp.notes.note-added.v1", "testapp.notes", 1));
        letter.Reason.Should().Contain("yaftenant");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Factory_SetsInMemoryTransportAndProvision()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var configuration = app.Services.GetRequiredService<IConfiguration>();

        (configuration["Messaging:Transport"], configuration["Messaging:Topology"]).Should().Be(("InMemory", "Provision"));
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task DerivedFactory_RunsTheAppOnItsTransport()
    {
        using var app = new FakeTransportFactory();
        await app.InitializeAsync().ConfigureAwait(true);
        var configuration = app.Services.GetRequiredService<IConfiguration>();

        var messaging = () => app.Messaging;

        // The app provisioned its topology on the fake and subscribed its consumer there.
        configuration["Messaging:Transport"].Should().Be(FakeTransport.Key);
        (app.Transport.TopologyCalls > 0, app.Transport.Subscriptions > 0).Should().Be((true, true));
        messaging.Should().Throw<InvalidOperationException>().WithMessage("*fake*");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task DefaultFactory_StaysOnTheInMemoryTransport()
    {
        using var app = await StartAsync().ConfigureAwait(true);

        var configuration = app.Services.GetRequiredService<IConfiguration>();

        var messaging = () => app.Messaging;

        // Messaging gives its operations only over the in-memory transport.
        configuration["Messaging:Transport"].Should().Be("InMemory");
        messaging.Should().NotThrow();
    }

    [Fact]
    public void AppWithoutMessaging_MessagingThrowsNamingAddYafMessaging()
    {
        using var host = Host.CreateApplicationBuilder().Build();

        var messaging = () => MessagingOperations.For(host.Services);

        messaging.Should().Throw<InvalidOperationException>().WithMessage("*AddYafMessaging*");
    }

    [Fact]
    public async Task For_AHostBuiltWithoutTheFactory_GivesTheSameOperations()
    {
        using var host = MessagingHost("InMemory", builder => { });
        var messaging = MessagingOperations.For(host.Services);

        // The host has no consumer of NoteAdded, so the delivered message reaches no one, and it has no outbox.
        await messaging.DeliverAsync(new NoteAdded(Guid.CreateVersion7()), TenantId.New(), ct: Ct).ConfigureAwait(true);
        await messaging.WaitForIdleAsync(Ct).ConfigureAwait(true);
        var redeliver = () => messaging.RedeliverAsync(MessageId.New(), Ct);

        messaging.Published<NoteAdded>().Should().BeEmpty();
        messaging.DeadLetters.Should().BeEmpty();
        await redeliver.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true);
    }

    [Fact]
    public void For_AHostWithAnotherTransport_ThrowsNamingMessagingTransport()
    {
        using var host = MessagingHost(OtherTransport.Key, builder => OtherTransport.Register(builder.Services));

        var messaging = () => MessagingOperations.For(host.Services);

        messaging.Should().Throw<InvalidOperationException>().WithMessage("*Messaging:Transport*");
    }

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var app = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await app.InitializeAsync().ConfigureAwait(true);
        return app;
    }

    private static Task AddNoteAsync(YafWebApplicationFactory<Program, TestAppContext> app, TenantId tenant, Guid id) =>
        app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            (await services.GetRequiredService<IDispatcher>().SendAsync(new AddNoteCommand(id), Ct).ConfigureAwait(true)).IsSuccess.Should().BeTrue());

    // The note's tenant and creator, the tenant's unpublished outbox rows, and the messages testapp.store-note handled in the tenant.
    private static async Task<(List<(Guid Tenant, Guid CreatedBy)> Notes, int Unpublished, List<Guid> Handled)> ReadAsync(
        YafWebApplicationFactory<Program, TestAppContext> app, TenantId tenant, Guid id)
    {
        (List<(Guid, Guid)>, int, List<Guid>) read = default;
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            var db = services.GetRequiredService<TestAppContext>();
            var notes = await db.Set<NoteData>().Where(note => note.Id == id).Select(note => new { note.TenantId, note.CreatedBy })
                .ToListAsync(Ct).ConfigureAwait(true);
            var unpublished = await db.Outbox.CountAsync(row => row.PublishedAt == null, Ct).ConfigureAwait(true);
            var handled = await db.Inbox.Where(row => row.Consumer == Consumer).Select(row => row.MessageId).ToListAsync(Ct).ConfigureAwait(true);
            read = ([.. notes.Select(note => (note.TenantId, note.CreatedBy))], unpublished, handled);
        }).ConfigureAwait(true);
        return read;
    }

    // A host with its own clock, as an app has, and messaging with no outbox, no inbox and no handler, built and never started.
    private static IHost MessagingHost(string transport, Action<HostApplicationBuilder> configure)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Configuration["Messaging:App"] = "testapp";
        builder.Configuration["Messaging:Service"] = "plain";
        builder.Configuration["Messaging:Transport"] = transport;
        builder.AddYafMessaging(messaging => messaging.PublishEventsFrom(typeof(NoteAdded).Assembly).UseTransportFromConfiguration());
        configure(builder);
        return builder.Build();
    }

    // A factory that runs the test app on FakeTransport, as a factory over a broker gives Messaging:Transport and registers the broker's transport.
    private sealed class FakeTransportFactory() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        public FakeTransport Transport { get; } = new();

        protected override IEnumerable<KeyValuePair<string, string?>> MessagingConfiguration() =>
        [
            KeyValuePair.Create<string, string?>("Messaging:Transport", FakeTransport.Key),
            KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),
        ];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(Transport.Register);
        }
    }

    // A transport that takes everything and delivers nothing, enough for the test app to start on it; it counts what the app asked of it.
    private sealed class FakeTransport : IMessageTransport
    {
        public const string Key = "Fake";

        private int _topologyCalls;
        private int _subscriptions;

        public string Name => "fake";

        public TransportCapabilities Capabilities => TransportCapabilities.DeadLetter;

        public int TopologyCalls => Volatile.Read(ref _topologyCalls);

        public int Subscriptions => Volatile.Read(ref _subscriptions);

        public void Register(IServiceCollection services) => services.AddKeyedSingleton<IMessageTransport>(Key, this);

        public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => ValueTask.CompletedTask;

        public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage)
        {
            Interlocked.Increment(ref _subscriptions);
            return new Subscription();
        }

        public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct)
        {
            Interlocked.Increment(ref _topologyCalls);
            return ValueTask.FromResult(new TopologyReport([]));
        }

        public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(HealthCheckResult.Healthy());

        private sealed class Subscription : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    // A transport of another key; For refuses it before it calls any member.
    private sealed class OtherTransport : IMessageTransport
    {
        public const string Key = "Other";

        public string Name => "other";

        public TransportCapabilities Capabilities => TransportCapabilities.DeadLetter;

        public static void Register(IServiceCollection services) => services.AddKeyedSingleton<IMessageTransport>(Key, new OtherTransport());

        public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) => throw new NotSupportedException();

        public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
