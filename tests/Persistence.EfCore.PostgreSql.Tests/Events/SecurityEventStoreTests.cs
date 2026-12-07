using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Events;

// Security events stored in yaf_security_events in transactions of their own, through a bounded queue and a hosted writer (05 §8, 09 §8;
// plan 0023, Q4, T52). The hosts are UnitOfWorkHost's, which validates scopes on build, on a database of their own as the runtime role.
[Trait("Category", "Docker")]
[Control("S10")]
public sealed class SecurityEventStoreTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task TenantViolationOfARefusedSave_IsStored()
    {
        using var host = await CreateHostAsync();
        var writer = await StartWriterAsync(host);
        using (var scope = host.CreateScope())
        {
            var save = () => scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
                async ct =>
                {
                    await scope.ServiceProvider.GetRequiredService<ICourseRepository>().AddAsync(Course.Create(CourseId.New(), "Algebra"), ct)
                        .ConfigureAwait(true);

                    // The row belongs to another tenant: the save is refused and the unit of work rolled back.
                    scope.ServiceProvider.GetRequiredService<CourseContext>().ChangeTracker.Entries<CourseData>().Single().Entity.TenantId =
                        Guid.CreateVersion7();
                    return Result.Success();
                },
                _ct).AsTask();

            await save.Should().ThrowAsync<InvalidOperationException>();
        }

        await writer.StopAsync(_ct);

        var row = (await StoredAsync(host)).Should().ContainSingle().Subject;
        row.Type.Should().Be(SecurityEventTypes.TenantViolation);
        row.Outcome.Should().Be(nameof(SecurityEventOutcome.Denied));
        row.Tenant.Should().Be(_tenant.Value);
    }

    [Fact]
    public async Task EventOutsideAUnitOfWork_IsStored()
    {
        using var host = await CreateHostAsync();
        await StartWriterAsync(host);
        using var scope = host.CreateScope();
        var clock = (FakeTimeProvider)scope.ServiceProvider.GetRequiredService<TimeProvider>();

        scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>().Record(Denied());

        // The writer stores what is queued every second, without a shutdown.
        List<SecurityEventRow> stored = [];
        for (var tick = 0; tick < 100 && stored.Count == 0; tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(TimeSpan.FromMilliseconds(50), _ct);
            stored = await StoredAsync(host);
        }

        stored.Should().ContainSingle().Which.Type.Should().Be(SecurityEventTypes.AuthzDenied);
    }

    [Fact]
    public async Task Shutdown_DrainsTheQueue()
    {
        using var host = await CreateHostAsync();
        var writer = await StartWriterAsync(host);
        using (var scope = host.CreateScope())
        {
            var recorder = scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>();
            for (var i = 0; i < 3; i++)
            {
                recorder.Record(Denied());
            }
        }

        await writer.StopAsync(_ct);

        (await StoredAsync(host)).Should().HaveCount(3);
    }

    [Fact]
    public void QueueFull_DropsAndLogs()
    {
        var logger = new FakeLogger<SecurityEventStore>();
        var store = new SecurityEventStore(logger);
        var events = Enumerable.Range(0, SecurityEventStore.Capacity + 1)
            .Select(_ => Denied() with { Id = Guid.CreateVersion7() })
            .ToList();

        events.ForEach(store.Write);

        store.Reader.Count.Should().Be(SecurityEventStore.Capacity);
        var record = logger.Collector.GetSnapshot().Should().ContainSingle().Subject;
        record.Id.Id.Should().Be(TelemetryCatalog.SecurityEventStoreFailed);
        record.Level.Should().Be(LogLevel.Error);
        record.Message.Should().Contain(events[^1].Id.ToString());
    }

    [Fact]
    public async Task Row_HoldsTheFieldsOf09()
    {
        using var host = await CreateHostAsync();
        var writer = await StartWriterAsync(host);
        var user = UserId.New();
        var initiator = UserId.New();
        var correlation = CorrelationId.New();
        using var activity = new Activity("security-event-test");
        activity.Start();
        using (var scope = host.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>().Record(Denied() with
            {
                Actor = Principal.User(user),
                Initiator = new PrincipalRef(PrincipalKind.User, initiator),
                Origin = "job",
                CorrelationId = correlation,
                Resource = "PublishCourse",
            });
        }

        await writer.StopAsync(_ct);

        var row = (await StoredAsync(host)).Should().ContainSingle().Subject;
        row.Id.Version.Should().Be(7);
        row.OccurredAt.Should().Be(new TestClock().Now);
        row.Type.Should().Be(SecurityEventTypes.AuthzDenied);
        row.Severity.Should().Be(nameof(SecurityEventSeverity.Warning));
        row.Tenant.Should().Be(_tenant.Value);
        row.Actor.Should().Be($"user:{user.Value}");
        row.Initiator.Should().Be($"user:{initiator.Value}");
        row.Origin.Should().Be("job");
        row.ClientAddress.Should().BeNull();
        row.CorrelationId.Should().Be(correlation.Value);
        row.TraceId.Should().Be(activity.TraceId.ToHexString());
        row.Outcome.Should().Be(nameof(SecurityEventOutcome.Denied));
        row.Resource.Should().Be("PublishCourse");
        row.Reason.Should().Be("core.authorization.forbidden");
        row.Data.Should().BeNull();
    }

    [Fact]
    public async Task Data_IsRedacted()
    {
        using var host = await CreateHostAsync();
        var writer = await StartWriterAsync(host);
        using (var scope = host.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>().Record(Denied() with { Data = new Export("ada@example.org", 2) });
        }

        await writer.StopAsync(_ct);

        var row = (await StoredAsync(host)).Should().ContainSingle().Subject;
        row.Data.Should().NotContain("ada@example.org");
        using var data = JsonDocument.Parse(row.Data!);
        data.RootElement.GetProperty(nameof(Export.Email)).GetString().Should().NotBe("ada@example.org");
        data.RootElement.GetProperty(nameof(Export.Records)).GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Writer_HostWithoutApplicationServices_DoesNotStart()
    {
        using var services = WriterHost(_ => { });
        var writer = Writer(services);

        await writer.StartAsync(_ct);
        await writer.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), _ct);

        writer.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        services.GetRequiredService<FakeLogCollector>().GetSnapshot().Should()
            .ContainSingle(record => record.Id.Id == TelemetryCatalog.SecurityEventStoreFailed);
    }

    [Fact]
    public async Task Writer_MigratorHost_DoesNotStart()
    {
        // As a service's migrator: it calls the application's registrations and runs the migrator worker.
        using var services = WriterHost(builder =>
        {
            builder.Services.AddYafApplication(_ => { });
            builder.Services.AddHostedService<MigratorWorker<CourseContext>>();
        });
        var writer = Writer(services);

        await writer.StartAsync(_ct);
        await writer.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), _ct);

        writer.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        services.GetRequiredService<FakeLogCollector>().GetSnapshot().Should()
            .NotContain(record => record.Id.Id == TelemetryCatalog.SecurityEventStoreFailed);
    }

    private static SecurityEvent Denied() => new()
    {
        Type = SecurityEventTypes.AuthzDenied,
        Severity = SecurityEventSeverity.Warning,
        Outcome = SecurityEventOutcome.Denied,
        Reason = "core.authorization.forbidden",
    };

    private static SecurityEventWriterService<CourseContext> Writer(IServiceProvider services)
        => services.GetServices<IHostedService>().OfType<SecurityEventWriterService<CourseContext>>().Single();

    // The services of AddYafPostgres for the course context, with what the test adds; the writer never reaches the database.
    private ServiceProvider WriterHost(Action<HostApplicationBuilder> configure)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", "Host=localhost;Database=none"),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", "Host=localhost;Database=none"),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        configure(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        return builder.Services.BuildServiceProvider();
    }

    private async Task<UnitOfWorkHost> CreateHostAsync()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"secevents_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        return new UnitOfWorkHost(database.RuntimeConnectionString, _tenant, new CourseChangedHandler.Reaction());
    }

    private async Task<SecurityEventWriterService<CourseContext>> StartWriterAsync(UnitOfWorkHost host)
    {
        using var scope = host.CreateScope();
        var writer = Writer(scope.ServiceProvider);
        await writer.StartAsync(_ct).ConfigureAwait(true);
        return writer;
    }

    private async Task<List<SecurityEventRow>> StoredAsync(UnitOfWorkHost host)
    {
        using var scope = host.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CourseContext>().SecurityEvents.AsNoTracking().ToListAsync(_ct).ConfigureAwait(true);
    }

    // The data of a data export: the subject's email, which is personal, and the number of records, which is not.
    private sealed record Export([property: PersonalData(PersonalDataCategory.Contact)] string Email, int Records);
}
