using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// Re-encryption reports what it leaves: a gauge and a log line by purpose, readiness degraded while values are left, and crypto.key_rotated
// when a pass of a purpose ends at zero after rewriting a value (05 §6; 12 §5, §6; 09 §8; plan 0023, T34). The learner is written by an
// instance of the service under the ring keys "test"; re-encryption runs in an instance of its own, whose scopes get their execution context
// only from the entry point, as a background host's do, under the keys of the next deployment.
[Trait("Category", "Docker")]
public sealed class ReEncryptionReportingTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Check = "yaf.reencryption.CourseContext";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TimeProvider _time = new TestClock().TimeProvider;
    private readonly KeyValuePair<string, string?>[] _before = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task Remaining_AboveZero_DegradesReadiness()
    {
        using var background = Background(await LearnerDatabaseAsync(), Rotated(KeyPurposes.Encryption));

        var remaining = await PassAsync(background, (reEncryption, ct) => reEncryption.CountRemainingAsync(ct));
        var ready = await ReadyAsync(background);

        remaining.Should().BeGreaterThan(0);
        ready.Status.Should().Be(HealthStatus.Degraded);
        ready.Entries[Check].Status.Should().Be(HealthStatus.Degraded);
    }

    [Fact]
    public async Task Remaining_IsAGaugeByPurposeAndALogLine()
    {
        using var background = Background(await LearnerDatabaseAsync(), Rotated(KeyPurposes.Encryption));
        using var scope = background.CreateScope();
        using var gauge = new MetricCollector<long>(
            scope.ServiceProvider.GetRequiredService<IMeterFactory>(),
            TelemetryCatalog.InfrastructureSource,
            TelemetryCatalog.CryptoReEncryptRemainingMetric);

        await PassAsync(background, (reEncryption, ct) => reEncryption.CountRemainingAsync(ct));

        // The recovery code under the old ring key and the learner's subject key wrapped under it; no hash under an old lookup key.
        gauge.GetMeasurementSnapshot().Select(measurement => (measurement.Tags["purpose"], measurement.Value))
            .Should().BeEquivalentTo([((object?)KeyPurposes.Encryption, 2L), (KeyPurposes.Lookup, 0L)]);
        scope.ServiceProvider.GetRequiredService<FakeLogCollector>().GetSnapshot().Where(record => record.Id.Id == TelemetryCatalog.ReEncryptionRemaining)
            .Select(record => (record.Level, Purpose: Value(record, "Purpose"), Remaining: Value(record, "Remaining")))
            .Should().BeEquivalentTo([(LogLevel.Information, KeyPurposes.Encryption, "2"), (LogLevel.Information, KeyPurposes.Lookup, "0")]);
    }

    [Fact]
    public async Task PassEndingAtZero_RecordsKeyRotated()
    {
        using var background = Background(await LearnerDatabaseAsync(), Rotated(KeyPurposes.Encryption));

        var remaining = await PassAsync(background, (reEncryption, ct) => reEncryption.RunAsync(ct));

        remaining.Should().Be(0);
        background.Events.Where(recorded => recorded.Type == SecurityEventTypes.CryptoKeyRotated)
            .Should().ContainSingle().Which.Resource.Should().Be(KeyPurposes.Encryption);
        (await ReadyAsync(background)).Entries[Check].Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task LookupRotation_PassEndingAtZero_RecordsKeyRotatedForLookup()
    {
        using var background = Background(await LearnerDatabaseAsync(), Rotated(KeyPurposes.Lookup));

        var remaining = await PassAsync(background, (reEncryption, ct) => reEncryption.RunAsync(ct));

        remaining.Should().Be(0);
        background.Events.Where(recorded => recorded.Type == SecurityEventTypes.CryptoKeyRotated)
            .Should().ContainSingle().Which.Resource.Should().Be(KeyPurposes.Lookup);
    }

    // A badge's code is a secret under the key ring, and BadgeContext keeps no subject keys: only the rewritten value counts.
    [Fact]
    public async Task RingKeyedValuesOnly_PassEndingAtZero_RecordsKeyRotated()
    {
        using var background = new Instance<BadgeContext>(await BadgeDatabaseAsync(), _tenant, Rotated(KeyPurposes.Encryption), _time, AsBackground);

        var remaining = await PassAsync(background, (reEncryption, ct) => reEncryption.RunAsync(ct));

        remaining.Should().Be(0);
        background.Events.Where(recorded => recorded.Type == SecurityEventTypes.CryptoKeyRotated)
            .Should().ContainSingle().Which.Resource.Should().Be(KeyPurposes.Encryption);
    }

    [Fact]
    public async Task NothingToDo_RecordsNothing()
    {
        using var background = Background(await LearnerDatabaseAsync(), _before);

        var remaining = await PassAsync(background, (reEncryption, ct) => reEncryption.RunAsync(ct));

        remaining.Should().Be(0);
        background.Events.Should().NotContain(recorded => recorded.Type == SecurityEventTypes.CryptoKeyRotated);
    }

    [Fact]
    public async Task Check_WritesNoDescriptionExceptionOrData()
    {
        using var background = Background(await LearnerDatabaseAsync(), Rotated(KeyPurposes.Lookup));
        await PassAsync(background, (reEncryption, ct) => reEncryption.CountRemainingAsync(ct));

        var entry = (await ReadyAsync(background)).Entries[Check];

        entry.Status.Should().Be(HealthStatus.Degraded);
        entry.Description.Should().BeNull();
        entry.Exception.Should().BeNull();
        entry.Data.Should().BeEmpty();
    }

    private async Task<long> PassAsync<TContext>(Instance<TContext> instance, Func<IReEncryption, CancellationToken, Task<long>> pass)
        where TContext : YafDbContext
    {
        using var scope = instance.CreateScope();
        return await pass(scope.ServiceProvider.GetRequiredService<IReEncryption>(), _ct).ConfigureAwait(true);
    }

    private static string? Value(FakeLogRecord record, string key)
        => record.StructuredState!.Single(pair => pair.Key == key).Value;

    // The background host has no request to set the context of a scope, so the accessor is the scope's own, which the entry point begins;
    // its logs go to a fake collector.
    private static void AsBackground(IServiceCollection services)
    {
        var scope = services.Single(descriptor => descriptor.ServiceType.FullName == "YAF.Application.Context.ExecutionContextScope").ServiceType;
        services.RemoveAll<IExecutionContextAccessor>();
        services.AddScoped(typeof(IExecutionContextAccessor), provider => provider.GetRequiredService(scope));
        services.AddLogging(logging => logging.AddFakeLogging());
    }

    // The ring keys of the deployment that makes a new key of the purpose current.
    private KeyValuePair<string, string?>[] Rotated(string purpose) =>
    [
        .. _before.Where(pair => pair.Key != $"Encryption:Current:{purpose}"),
        KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:next", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
        KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", "next"),
    ];

    // A migrated database with one learner written under the keys "test"; its runtime connection string.
    private async Task<string> LearnerDatabaseAsync()
    {
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString;
        using var service = new Instance<CourseContext>(connectionString, _tenant, _before, _time);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct).ConfigureAwait(true);
        return connectionString;
    }

    // A database with the table of BadgeContext, created as the migrator, and one badge written under the keys "test"; its runtime
    // connection string.
    private async Task<string> BadgeDatabaseAsync()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"reporting_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        using (var migrator = new Instance<BadgeContext>(database.MigratorConnectionString, _tenant, _before, _time))
        {
            using var scope = migrator.CreateScope();
            var context = new BadgeContext(
                scope.ServiceProvider.GetRequiredService<DbContextOptions<BadgeContext>>(),
                scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
            await using (context.ConfigureAwait(true))
            {
                await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
            }
        }

        using var service = new Instance<BadgeContext>(database.RuntimeConnectionString, _tenant, _before, _time);
        await service.SaveAsync(
            (db, tracker) => new BadgeRepository(db, tracker).AddAsync(Badge.Create(BadgeId.New(), "badge-0001"), _ct).AsTask(), _ct).ConfigureAwait(true);
        return database.RuntimeConnectionString;
    }

    private Instance<CourseContext> Background(string connectionString, IEnumerable<KeyValuePair<string, string?>> keys)
        => new(connectionString, _tenant, keys, _time, AsBackground);

    private async Task<HealthReport> ReadyAsync(Instance<CourseContext> instance)
    {
        using var scope = instance.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(registration => registration.Tags.Contains(YafHealthTags.Ready), _ct).ConfigureAwait(true);
    }

    private sealed class BadgeRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Badge, BadgeId, BadgeData, Badge.IMemento>(db, tracker)
    {
        protected override IQueryable<BadgeData> WithChildren(IQueryable<BadgeData> source) => source;
    }
}
