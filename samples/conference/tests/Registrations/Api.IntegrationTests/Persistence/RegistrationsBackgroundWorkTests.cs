using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Persistence.EfCore.Migrator;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Samples.Conference.Registrations.Application;
using YAF.Samples.Conference.Registrations.Infrastructure;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Persistence;

// The background work of Registrations (05 §2, §4; 06 §3; 07 §1, §4; 04 §9): migration RegistrationsBackgroundWork creates the outbox, the
// jobs and cron tables, the process state, the leases and the business events; the API runs the job runners and the cron trigger, the
// migrator none; the outbox publishes the events of Conference.Contracts.Registrations. Rows are written and read with SQL, as the runtime
// role under the row-level security of the tenant the scope names. Each test acts in tenants of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class RegistrationsBackgroundWorkTests(RegistrationsApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly TenantId _other = app.NewTenant();
    private readonly UserId _user = UserId.New();

    // A finished job and a completed process of the other tenant, which no runner claims and no router loads.
    [Fact]
    [Control("S4")]
    public async Task JobAndProcessStateOfAnotherTenant_AreInvisibleWithoutElevationAsync()
    {
        var (job, process) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        // Outside a unit of work the context's statements run read-only, so the rows are written in one.
        await app.SeedAsync(_other, Principal.User(_user), services => services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            async ct =>
            {
                var database = services.GetRequiredService<RegistrationsDbContext>().Database;
                await database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO yaf_jobs (id, tenant_id, name, queue, payload, correlation_id, not_before, attempts, max_attempts, claim_no, created_at,
                        completed_at, status)
                    VALUES ({job}, {_other.Value}, 'registrations.test', 'default', {"{}"}::jsonb, {Guid.CreateVersion7()}, now(), 1, 5, 1, now(),
                        now(), 'succeeded')
                    """, ct).ConfigureAwait(true);
                await database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO yaf_process_state (id, tenant_id, process_type, correlation_key, data, status, version, created_at, updated_at)
                    VALUES ({process}, {_other.Value}, 'registrations.test', {process.ToString()}, {"{}"}::jsonb, 'completed', 1, now(), now())
                    """, ct).ConfigureAwait(true);
                return Result.Success();
            },
            _ct).AsTask()).ConfigureAwait(true);

        var seen = await CountAsync(_tenant, job, process).ConfigureAwait(true);
        var own = await CountAsync(_other, job, process).ConfigureAwait(true);

        (seen, own).Should().Be((0, 2));
    }

    [Fact]
    public async Task Host_RunsTheJobRunnersAndTheCronTriggerAsync()
    {
        // The runners and the trigger log their start once their loops run, which the start of the host does not wait for.
        await Eventually.Async(
            () =>
            {
                var started = app.Logs.GetSnapshot();
                started.Where(record => record.Id.Id == TelemetryCatalog.JobRunnerStarted).Select(record => record.GetStructuredStateValue("Queue"))
                    .Should().BeEquivalentTo("default", "cron", "maintenance");
                started.Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.CronTriggerStarted);
                return Task.CompletedTask;
            },
            TimeSpan.FromSeconds(30),
            _ct).ConfigureAwait(true);
    }

    // The registrations of Registrations.Migrator's Program, as MigratorHostTests runs them: the migrator migrates and exits, and starts no
    // runner and no trigger.
    [Fact]
    public async Task MigratorHost_RunsNoneAsync()
    {
        var settings = app.Services.GetRequiredService<IConfiguration>();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            ((string[])["ConnectionStrings", "Postgres", "Encryption"]).SelectMany(section => settings.GetSection(section).AsEnumerable()));
        builder.Logging.AddFakeLogging();
        builder.AddRegistrationsApplication();
        builder.AddRegistrationsInfrastructure();
        builder.Services.AddHostedService<MigratorWorker<RegistrationsDbContext>>();
        using var host = builder.Build();
        var logs = host.Services.GetFakeLogCollector();

        await host.RunAsync(_ct).WaitAsync(TimeSpan.FromMinutes(1), _ct).ConfigureAwait(true);

        Environment.ExitCode.Should().Be(0);
        logs.GetSnapshot().Should().NotContain(record =>
            record.Id.Id == TelemetryCatalog.JobRunnerStarted || record.Id.Id == TelemetryCatalog.CronTriggerStarted);
    }

    // A unit of work that publishes the first contract Registrations owns: the row is written to yaf_outbox and the relay sends it.
    [Fact]
    public async Task Module_RegistersTheOutboxAndTheEventsOfItsContractsAsync()
    {
        var requested = new ReserveSeatRequestedV1(Guid.CreateVersion7(), Guid.CreateVersion7());

        await app.SeedAsync(_tenant, Principal.User(_user), async services =>
        {
            var publisher = services.GetRequiredService<IIntegrationEventPublisher>();
            await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
                _ =>
                {
                    publisher.Publish(requested, new PublishOptions(requested.SessionId.ToString()));
                    return ValueTask.FromResult(Result.Success());
                },
                _ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        app.Messaging.Published<ReserveSeatRequestedV1>().Should().ContainSingle(published => published == requested);
    }

    // The rows of the job and the process that the scope of the tenant sees.
    private async Task<int> CountAsync(TenantId tenant, Guid job, Guid process)
    {
        var count = -1;
        await app.SeedAsync(tenant, Principal.User(_user), async services => count = await services
            .GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<int>(
                $"""
                SELECT ((SELECT count(*) FROM yaf_jobs WHERE id = {job}) + (SELECT count(*) FROM yaf_process_state WHERE id = {process}))::int AS "Value"
                """)
            .SingleAsync(_ct).ConfigureAwait(true)).ConfigureAwait(true);
        return count;
    }
}
