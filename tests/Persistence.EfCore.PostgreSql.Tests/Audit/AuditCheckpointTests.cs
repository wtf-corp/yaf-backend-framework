using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// Before a month of the audit trail is dropped, the head of each tenant's chain in it is written as a checkpoint signed under the audit ring
// (05 §7, Retention by partition; 09 §6; 11 §4; plan 0023, T46). The writer runs only in the system principal's standing cross-tenant
// elevation, which its caller begins. A snapshot's xmin is held back by a transaction open anywhere on the server, so the class has a
// container of its own; the writers' clocks stand in January 2026, or in February for a row of the next month.
[Trait("Category", "Docker")]
[Control("C-LG-2")]
public sealed class AuditCheckpointTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly DateOnly s_january = new(2026, 1, 1);
    private static readonly DateTimeOffset s_inFebruary = new(2026, 2, 10, 0, 0, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _first = TenantId.New();
    private readonly TenantId _second = TenantId.New();
    private readonly TenantId _third = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task WriteAsync_Month_OneSignedCheckpointPerTenantWithRows()
    {
        var connection = await NewDatabaseAsync();
        using var first = Writer(connection, _first);
        using var second = Writer(connection, _second);
        using var third = Writer(connection, _third, s_inFebruary);
        using var system = System(connection);
        await SaveCourseAsync(first, "First");
        await SaveCourseAsync(second, "Second");
        await SaveCourseAsync(third, "In February");

        await WriteAsync(system, s_january);

        var checkpoints = await CheckpointsAsync(system);
        checkpoints.Select(checkpoint => (checkpoint.TenantId, checkpoint.Month, checkpoint.KeyId))
            .Should().BeEquivalentTo([(_first.Value, s_january, "test"), (_second.Value, s_january, "test")]);
        checkpoints.Should().AllSatisfy(checkpoint => checkpoint.Signature.Should().MatchRegex("^[0-9a-f]{64}$"));
    }

    [Fact]
    public async Task Checkpoint_HoldsLastSequenceHashAndCount()
    {
        var connection = await NewDatabaseAsync();
        using var january = Writer(connection, _first);
        using var february = Writer(connection, _first, s_inFebruary);
        using var system = System(connection);
        await SaveCourseAsync(january, "One");
        await SaveCourseAsync(january, "Two");
        await SealAsync(system);
        await SaveCourseAsync(february, "Three");
        await SealAsync(system);

        await WriteAsync(system, s_january);

        var seals = await january.ReadAsync((db, _) => db.AuditSeals.AsNoTracking().OrderBy(seal => seal.Sequence).ToListAsync(_ct));
        var checkpoint = (await CheckpointsAsync(system)).Single();
        (checkpoint.LastSequence, checkpoint.LastHash, checkpoint.RowCount).Should().Be((2L, seals[1].Hash, 2L));
    }

    [Fact]
    public async Task Signature_IsHmacUnderTheAuditRing()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var system = System(connection);
        await SaveCourseAsync(writer, "Signed");

        await WriteAsync(system, s_january);

        var checkpoint = (await CheckpointsAsync(system)).Single();
        var key = Convert.FromBase64String(_keys.Single(pair => pair.Key == $"Encryption:Keys:{KeyPurposes.Audit}:test").Value!);
        checkpoint.Signature.Should().Be(Convert.ToHexStringLower(HMACSHA256.HashData(key, AuditCheckpoints.Canonical(checkpoint))));
    }

    [Fact]
    public async Task WriteAsync_UnsealedRowsInMonth_SealsFirst()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var system = System(connection);
        await SaveCourseAsync(writer, "Unsealed one");
        await SaveCourseAsync(writer, "Unsealed two");

        await WriteAsync(system, s_january);

        var seals = await writer.ReadAsync((db, _) => db.AuditSeals.AsNoTracking().CountAsync(_ct));
        var checkpoint = (await CheckpointsAsync(system)).Single();
        (seals, checkpoint.LastSequence, checkpoint.RowCount).Should().Be((2, 2L, 2L));
    }

    [Fact]
    public async Task WriteAsync_RowLeftUnsealed_ThrowsAndWritesNone()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var system = System(connection);
        using var scope = writer.CreateScope();
        var held = scope.ServiceProvider.GetRequiredService<CourseContext>();
        var open = await held.Database.BeginTransactionAsync(_ct);
        await using var disposeOpen = open.ConfigureAwait(true);
        await held.Database.ExecuteSqlAsync($"SELECT pg_current_xact_id()", _ct);
        await SaveCourseAsync(writer, "Committed behind an older transaction");

        var thrown = await Record.ExceptionAsync(() => WriteAsync(system, s_january));

        thrown.Should().BeOfType<InvalidOperationException>();
        (await CheckpointsAsync(system)).Should().BeEmpty();
    }

    [Fact]
    public void AuditContext_RequiresTheAuditRing()
    {
        var audited = new ServiceCollection();
        audited.AddYafDbContext<CourseContext>(_ => { });
        var unaudited = new ServiceCollection();
        unaudited.AddYafDbContext<TransactionScopeHost.NoteContext>(_ => { });

        using var auditedProvider = audited.BuildServiceProvider();
        using var unauditedProvider = unaudited.BuildServiceProvider();

        auditedProvider.GetYafKeyPurposes().Should().Contain(KeyPurposes.Audit);
        audited.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IAuditCheckpoints));
        unauditedProvider.GetYafKeyPurposes().Should().NotContain(KeyPurposes.Audit);
        unaudited.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IAuditCheckpoints));
    }

    [Fact]
    public async Task WriteAsync_OutsideTheSystemPrincipalsStandingElevation_Throws()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var system = System(connection);
        using var elevatedUser = Writer(connection, _first, configure: services => services.AddSingleton<IPermissionEvaluator>(new GrantsAll()));
        await SaveCourseAsync(writer, "Not checkpointed");

        var unelevated = await Record.ExceptionAsync(() => WriteUnelevatedAsync(system));
        var asUser = await Record.ExceptionAsync(() => WriteAsync(elevatedUser, s_january));

        unelevated.Should().BeOfType<InvalidOperationException>();
        asUser.Should().BeOfType<InvalidOperationException>();
        (await CheckpointsAsync(system)).Should().BeEmpty();
    }

    private async Task<string> NewDatabaseAsync() => (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString;

    private Instance<CourseContext> Writer(
        string connection, TenantId tenant, DateTimeOffset? now = null, Action<IServiceCollection>? configure = null)
        => new(connection, tenant, _keys, (now is { } start ? new TestClock(start) : new TestClock()).TimeProvider, configure);

    // A host whose scopes act as the system principal, as the partition maintenance's does.
    private Instance<CourseContext> System(string connection) => new(
        connection,
        _first,
        _keys,
        new TestClock().TimeProvider,
        services => services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("partition-maintenance", _first)));

    private async Task SaveCourseAsync(Instance<CourseContext> writer, string title)
    {
        var course = new CourseData();
        Course.Create(CourseId.New(), title).Snapshot(course);
        await writer.SaveAsync(
            (db, _) =>
            {
                db.Courses.Add(course);
                return Task.CompletedTask;
            },
            _ct).ConfigureAwait(true);
    }

    // Runs the work in a scope of the host, inside a cross-tenant elevation, as the caller of the writer does.
    private async Task<T> ElevatedAsync<T>(Instance<CourseContext> host, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = host.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("partition-maintenance", _ct)
            .ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope.ServiceProvider).ConfigureAwait(true);
        }
    }

    private Task<bool> WriteAsync(Instance<CourseContext> host, DateOnly month) => ElevatedAsync(host, async services =>
    {
        await services.GetRequiredService<IAuditCheckpoints>().WriteAsync(month, _ct).ConfigureAwait(true);
        return true;
    });

    private async Task WriteUnelevatedAsync(Instance<CourseContext> host)
    {
        using var scope = host.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAuditCheckpoints>().WriteAsync(s_january, _ct).ConfigureAwait(true);
    }

    private Task<int> SealAsync(Instance<CourseContext> host)
        => ElevatedAsync(host, services => services.GetRequiredService<IAuditSealer>().SealAsync(_ct));

    // The checkpoints of every tenant.
    private Task<List<AuditCheckpointRow>> CheckpointsAsync(Instance<CourseContext> system) => ElevatedAsync(system, services =>
        services.GetRequiredService<CourseContext>().AuditCheckpoints.AsNoTracking().ToListAsync(_ct));

    private sealed class GrantsAll : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct)
            => ValueTask.FromResult(true);

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(true);
    }
}
