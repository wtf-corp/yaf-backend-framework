using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// A running service over the test model, as an app builds one: the course context on a database of its own as the runtime role, an outbox
// and an inbox in it, the consumers of this folder on the in-memory transport, and a privilege source that grants courses:enrol to Holder.
// Tests drive it through MessagingOperations only.
internal sealed class InboxHost : IAsyncDisposable
{
    private readonly string _connectionString;
    private readonly IHost _host;

    private InboxHost(string connectionString)
    {
        _connectionString = connectionString;
        var builder = Builder(connectionString);
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
            KeyValuePair.Create<string, string?>("Messaging:Service", "inbox"),
            KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
        ]);
        builder.Services.AddLogging();
        builder.Services.AddSingleton(Recorder);
        builder.Services.AddSingleton<IPrivilegeSource>(new HolderPrivilegeSource(Holder));
        builder.Services.AddSingleton(new CourseChangedHandler.Reaction());
        builder.Services.AddScoped<ICourseRepository>(provider =>
            new CourseRepository(provider.GetRequiredService<CourseContext>(), provider.GetRequiredService<IAggregateTracker>()));

        // Created here, the consumers are seen as used (CA1812); the registry of this assembly registers them again.
        builder.Services.AddScoped(provider => new StoreCourseOnCourseRequested(
                provider.GetRequiredService<IDispatcher>(), provider.GetRequiredService<IExecutionContextAccessor>(), provider))
            .AddScoped(provider => new AnnounceCourseOnCourseRequested(provider.GetRequiredService<IExecutionContextAccessor>(), provider));
        builder.Services.AddYafApplication(app => app
            .AddHandlersFrom<InboxHost>()
            .AddCapabilities<InboxCapabilities>()
            .UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafPostgres<CourseContext>("courses");
        builder.Services.AddYafIdempotency<CourseContext>();
        builder.AddYafMessaging(messaging => messaging
            .UseOutbox<CourseContext>()
            .UseInbox<CourseContext>()
            .PublishEventsFrom(typeof(CourseOpenedV1).Assembly)
            .AddHandlersFrom<InboxHost>()
            .UseTransportFromConfiguration());
        _host = builder.Build();
    }

    public UserId Holder { get; } = UserId.New();

    public InboxRecorder Recorder { get; } = new();

    public MessagingOperations Messaging => MessagingOperations.For(_host.Services);

    // Creates and migrates a database on the container, and starts the host on it.
    public static async Task<InboxHost> StartAsync(YafPostgreSqlFixture postgres, CancellationToken ct)
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"inbox_{Guid.CreateVersion7():N}", ct).ConfigureAwait(true);
        var host = new InboxHost(database.RuntimeConnectionString);
        await host._host.StartAsync(ct).ConfigureAwait(true);
        return host;
    }

    // Delivers the event in the tenant, with the initiator if any, and waits until the host is idle.
    public async Task DeliverAsync(CourseRequestedV1 e, TenantId tenant, UserId? initiator, CancellationToken ct)
    {
        var from = initiator is { } user ? new PrincipalRef(PrincipalKind.User, user) : null;
        await Messaging.DeliverAsync(e, tenant, from, ct: ct).ConfigureAwait(true);
        await Messaging.WaitForIdleAsync(ct).ConfigureAwait(true);
    }

    // Delivers the message again with its id, as a broker's duplicate, and waits until the host is idle.
    public async Task RedeliverAsync(Guid messageId, CancellationToken ct)
    {
        await Messaging.RedeliverAsync(MessageId.From(messageId), ct).ConfigureAwait(true);
        await Messaging.WaitForIdleAsync(ct).ConfigureAwait(true);
    }

    // Whether the host's permission evaluator finds courses:enrol for the user in the tenant.
    public async Task<bool> HoldsAsync(UserId user, TenantId tenant, CancellationToken ct)
    {
        using var scope = _host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IPermissionEvaluator>()
            .HoldsAsync(Principal.User(user), tenant, "courses", "enrol", ct).ConfigureAwait(true);
    }

    // The courses, inbox rows and outbox rows of the tenant, as a user of the tenant reads them through a context of their own.
    public async Task<TenantRows> ReadAsync(TenantId tenant, CancellationToken ct)
    {
        var builder = Builder(_connectionString);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
        builder.AddYafPostgres<CourseContext>("courses");
        var services = builder.Services.BuildServiceProvider();
        await using (services.ConfigureAwait(true))
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CourseContext>();
            return new TenantRows(
                await db.Courses.AsNoTracking().ToListAsync(ct).ConfigureAwait(true),
                await db.Inbox.AsNoTracking().ToListAsync(ct).ConfigureAwait(true),
                await db.Outbox.AsNoTracking().ToListAsync(ct).ConfigureAwait(true));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None).ConfigureAwait(true);
        _host.Dispose();
    }

    // A builder with the connection string of the database as the runtime role, the host's clock and generated keys.
    private static HostApplicationBuilder Builder(string connectionString)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        return builder;
    }

    internal sealed record TenantRows(IReadOnlyList<CourseData> Courses, IReadOnlyList<InboxRow> Inbox, IReadOnlyList<OutboxRow> Outbox);

    // The test model's repository on the repository base, as UnitOfWorkHost registers it.
    private sealed class CourseRepository(CourseContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker), ICourseRepository
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
