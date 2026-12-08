using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Persistence.EfCore.Tenancy;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// Re-encryption rewrites the values that are not under the current key of their ring (05 §6, Rotation; ADR-0011; plan 0023, T32). The data
// is written by an instance of the service as a user of its tenant; re-encryption runs in an instance of its own, whose scopes get their
// execution context only from the entry point, as a background host's do. Each deployment is a new instance with the ring keys it is given.
[Trait("Category", "Docker")]
[Control("C-CR-1")]
public sealed class RotationTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TimeProvider _time = new TestClock().TimeProvider;

    [Fact]
    public async Task ThreeDeployments_EveryValueReadableAndEndsAtZero()
    {
        var before = Instance<CohortContext>.NewRingKeys();
        var connectionString = await DatabaseAsync<CohortContext>(before, (options, services) => new CohortContext(options, services));
        var cohort = Cohort.Create(CohortId.New());
        cohort.AddMentor(MentorId.New(), Email(1, "mentor"));
        cohort.AddMentor(MentorId.New(), Email(2, "mentor"));
        using (var service = Service<CohortContext>(connectionString, before))
        {
            await service.SaveAsync((db, tracker) => new CohortRepository(db, tracker).AddAsync(cohort, _ct).AsTask(), _ct);
        }

        // Deployment 1 adds the key; deployment 2 makes it current and re-encrypts; deployment 3 removes the old key.
        var added = WithKey(before, KeyPurposes.Encryption, "next");
        var current = WithCurrent(added, KeyPurposes.Encryption, "next");
        var removed = Without(current, KeyPurposes.Encryption, "test");
        var afterAdding = await RunAsync<CohortContext>(connectionString, added);
        var pending = await CountRemainingAsync<CohortContext>(connectionString, current);
        var afterRotating = await RunAsync<CohortContext>(connectionString, current);
        using var last = Service<CohortContext>(connectionString, removed);

        afterAdding.Should().Be(0);
        pending.Should().Be(2);
        afterRotating.Should().Be(0);
        (await CountRemainingAsync<CohortContext>(connectionString, removed)).Should().Be(0);
        (await last.ReadAsync((db, _) => db.Database.SqlQuery<string>($"SELECT contact_protected AS \"Value\" FROM mentors").ToListAsync(_ct)))
            .Should().AllSatisfy(stored => stored.Should().StartWith("yaf1:next:"));
        (await last.ReadAsync((db, tracker) => ContactsAsync(db, tracker, cohort.Id)))
            .Should().BeEquivalentTo(SyntheticData.Email(1, "mentor"), SyntheticData.Email(2, "mentor"));
    }

    [Fact]
    public async Task RunAsync_SoftDeletedRow_IsRewritten()
    {
        var before = Instance<BadgeContext>.NewRingKeys();
        var connectionString = await DatabaseAsync<BadgeContext>(before, (options, services) => new BadgeContext(options, services));
        var badge = Badge.Create(BadgeId.New(), "badge-0001");
        using var service = Service<BadgeContext>(connectionString, before);
        await service.SaveAsync((db, tracker) => new BadgeRepository(db, tracker).AddAsync(badge, _ct).AsTask(), _ct);
        await service.SaveAsync((db, _) => db.Database.ExecuteSqlAsync($"UPDATE badges SET deleted_at = now()", _ct), _ct);
        var rotated = WithCurrent(WithKey(before, KeyPurposes.Encryption, "next"), KeyPurposes.Encryption, "next");

        var remaining = await RunAsync<BadgeContext>(connectionString, rotated);

        remaining.Should().Be(0);
        var stored = new BadgeData
        {
            Id = badge.Id.Value,
            CodeProtected = await service.ReadAsync((db, _) => db.Database.SqlQuery<string>($"SELECT code_protected AS \"Value\" FROM badges").SingleAsync(_ct)),
        };
        stored.CodeProtected.Should().StartWith("yaf1:next:");
        using var last = Service<BadgeContext>(connectionString, Without(rotated, KeyPurposes.Encryption, "test"));
        await last.ReadAsync(async (db, _) =>
        {
            await db.GetService<IFieldProtector>().UnprotectAsync([new ProtectedRow(stored, _tenant)], _ct).ConfigureAwait(true);
            return stored;
        });
        stored.Code.Should().Be("badge-0001");
    }

    [Fact]
    public async Task IncludingSoftDeleted_OtherTenantsDeletedRow_StaysInvisible()
    {
        var keys = Instance<BadgeContext>.NewRingKeys();
        var connectionString = await DatabaseAsync<BadgeContext>(keys, (options, services) => new BadgeContext(options, services));
        var mine = Badge.Create(BadgeId.New(), "badge-0001");
        using var service = Service<BadgeContext>(connectionString, keys);
        using var theirs = new Instance<BadgeContext>(connectionString, TenantId.New(), keys, _time);
        await service.SaveAsync((db, tracker) => new BadgeRepository(db, tracker).AddAsync(mine, _ct).AsTask(), _ct);
        await theirs.SaveAsync((db, tracker) => new BadgeRepository(db, tracker).AddAsync(Badge.Create(BadgeId.New(), "badge-0002"), _ct).AsTask(), _ct);

        // The badges table has no row-level security, so the update marks both rows deleted and only the query filter tells the tenants apart.
        await service.SaveAsync((db, _) => db.Database.ExecuteSqlAsync($"UPDATE badges SET deleted_at = now()", _ct), _ct);

        var visible = await service.ReadAsync((db, _) => db.Badges.IncludingSoftDeleted().Select(badge => badge.Id).ToListAsync(_ct));

        visible.Should().Equal(mine.Id.Value);
    }

    [Fact]
    public async Task RunAsync_ClearValueInProtectedColumn_IsEncrypted()
    {
        var keys = Instance<CourseContext>.NewRingKeys();
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        using var service = Service<CourseContext>(connectionString, keys);
        var learner = NewLearner(1);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        await service.SaveAsync(
            (db, _) => db.Database.ExecuteSqlAsync(
                $"UPDATE learners SET recovery_code_protected = {"recovery-0001"}, accommodation_protected = {"step-free access (synthetic)"}", _ct),
            _ct);

        var remaining = await RunAsync<CourseContext>(connectionString, keys);

        remaining.Should().Be(0);
        (await service.ReadAsync((db, _) => db.Database
                .SqlQuery<string>($"SELECT unnest(ARRAY[recovery_code_protected, accommodation_protected]) AS \"Value\" FROM learners").ToListAsync(_ct)))
            .Should().SatisfyRespectively(
                recoveryCode => recoveryCode.Should().StartWith("yaf1:test:"),
                accommodation => accommodation.Should().StartWith("yaf1:s."));
        Clear((await service.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).FindAsync(learner.Id, _ct).AsTask()))!)
            .Should().Be(Clear(learner));
    }

    [Fact]
    public async Task RunAsync_HashUnderOldLookupKey_IsRewritten()
    {
        var before = Instance<CourseContext>.NewRingKeys();
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        var learner = NewLearner(1);
        using (var service = Service<CourseContext>(connectionString, before))
        {
            await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        }

        var rotated = WithCurrent(WithKey(before, KeyPurposes.Lookup, "next"), KeyPurposes.Lookup, "next");
        var remaining = await RunAsync<CourseContext>(connectionString, rotated);
        using var last = Service<CourseContext>(connectionString, Without(rotated, KeyPurposes.Lookup, "test"));
        var email = Email(1, "learner");

        remaining.Should().Be(0);
        (await last.ReadAsync((db, _) => db.Database.SqlQuery<string>($"SELECT email_hash AS \"Value\" FROM learners").SingleAsync(_ct)))
            .Should().StartWith("next:");
        (await last.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).MatchingAsync(l => l.Email == email, _ct).AsTask()))
            .Should().ContainSingle().Which.Id.Should().Be(learner.Id);
    }

    [Fact]
    public async Task RunAsync_ErasedValueAfterLookupRotation_ClearsTheHashAndEndsAtZero()
    {
        var before = Instance<CourseContext>.NewRingKeys();
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        var learner = NewLearner(1);
        using var service = Service<CourseContext>(connectionString, before);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        await service.SaveAsync((db, _) => db.GetService<ISubjectKeys>().DestroyAsync(DataSubjectId.From(learner.Id.Value), _ct), _ct);
        var rotated = WithCurrent(WithKey(before, KeyPurposes.Lookup, "next"), KeyPurposes.Lookup, "next");

        var remaining = await RunAsync<CourseContext>(connectionString, rotated);

        remaining.Should().Be(0);
        (await service.ReadAsync((db, _) => db.Database.SqlQuery<string?>($"SELECT email_hash AS \"Value\" FROM learners").SingleAsync(_ct)))
            .Should().BeNull();
    }

    [Fact]
    public async Task RunAsync_ConcurrentWrite_Wins()
    {
        var before = Instance<CourseContext>.NewRingKeys();
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        var rotated = WithCurrent(WithKey(before, KeyPurposes.Encryption, "next"), KeyPurposes.Encryption, "next");
        var learner = NewLearner(1);
        using var service = Service<CourseContext>(connectionString, rotated);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        await service.SaveAsync(
            (db, _) => db.Database.ExecuteSqlAsync($"UPDATE learners SET recovery_code_protected = {"recovery-0001"}", _ct),
            _ct);

        // The service changes the recovery code after re-encryption has read the row and before it writes it back.
        var remaining = await RunAsync<CourseContext>(connectionString, rotated, services => BeforeProtecting(
            services,
            () => service.SaveAsync(
                async (db, tracker) =>
                {
                    var repository = new LearnerRepository(db, tracker);
                    var found = await repository.FindAsync(learner.Id, _ct).ConfigureAwait(true);
                    await repository.UpdateAsync(WithRecoveryCode(found!, "recovery-changed"), _ct).ConfigureAwait(true);
                },
                _ct)));

        remaining.Should().Be(0);
        Clear((await service.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).FindAsync(learner.Id, _ct).AsTask()))!)
            .RecoveryCode.Should().Be("recovery-changed");
    }

    [Fact]
    public async Task RunAsync_AcrossTenants_RecordsOneElevation()
    {
        var before = Instance<CourseContext>.NewRingKeys();
        var connectionString = (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString;
        var other = TenantId.New();
        using var mine = Service<CourseContext>(connectionString, before);
        using var theirs = new Instance<CourseContext>(connectionString, other, before, _time);
        await mine.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);
        await theirs.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(2), _ct).AsTask(), _ct);
        using var background = Background<CourseContext>(
            connectionString, WithCurrent(WithKey(before, KeyPurposes.Encryption, "next"), KeyPurposes.Encryption, "next"));

        var remaining = await RunAsync(background);

        remaining.Should().Be(0);
        (await mine.ReadAsync((db, _) => RecoveryCodeAsync(db))).Should().StartWith("yaf1:next:");
        (await theirs.ReadAsync((db, _) => RecoveryCodeAsync(db))).Should().StartWith("yaf1:next:");
        background.Events.Where(recorded => recorded.Type == SecurityEventTypes.ElevationStarted)
            .Should().ContainSingle().Which.Reason.Should().Be("re-encryption");
    }

    private static EmailAddress Email(int index, string role) => EmailAddress.Create(SyntheticData.Email(index, role)).Value;

    private static KeyValuePair<string, string?>[] WithKey(IEnumerable<KeyValuePair<string, string?>> keys, string purpose, string id)
        => [.. keys, KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:{id}", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))];

    private static KeyValuePair<string, string?>[] WithCurrent(IEnumerable<KeyValuePair<string, string?>> keys, string purpose, string id)
        => [.. keys.Where(pair => pair.Key != $"Encryption:Current:{purpose}"), KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", id)];

    private static KeyValuePair<string, string?>[] Without(IEnumerable<KeyValuePair<string, string?>> keys, string purpose, string id)
        => [.. keys.Where(pair => pair.Key != $"Encryption:Keys:{purpose}:{id}")];

    private static Learner WithRecoveryCode(Learner learner, string recoveryCode)
    {
        var data = new LearnerData();
        learner.Snapshot(data);
        data.RecoveryCode = recoveryCode;
        return Learner.Restore(data);
    }

    // The background host has no request to set the context of a scope, so the accessor is the scope's own, which the entry point begins.
    private static void AsBackground(IServiceCollection services)
    {
        var scope = services.Single(descriptor => descriptor.ServiceType.FullName == "YAF.Application.Context.ExecutionContextScope").ServiceType;
        services.RemoveAll<IExecutionContextAccessor>();
        services.AddScoped(typeof(IExecutionContextAccessor), provider => provider.GetRequiredService(scope));
    }

    // Wraps the field protector so that the action runs, once, before the first protect call.
    private static void BeforeProtecting(IServiceCollection services, Func<Task> action)
    {
        var registered = services.Single(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
        services.Remove(registered);
        var once = new Once(action);
        services.AddScoped<IFieldProtector>(provider
            => new InterleavingProtector((IFieldProtector)ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!), once));
    }

    private Task<string> RecoveryCodeAsync(CourseContext db)
        => db.Database.SqlQuery<string>($"SELECT recovery_code_protected AS \"Value\" FROM learners").SingleAsync(_ct);

    private async Task<List<string>> ContactsAsync(CohortContext db, IAggregateTracker tracker, CohortId id)
    {
        var data = new CohortData();
        (await new CohortRepository(db, tracker).FindAsync(id, _ct).ConfigureAwait(true))!.Snapshot(data);
        return [.. data.MentorRows.Select(mentor => mentor.Contact.Value)];
    }

    private async Task<long> RunAsync<TContext>(
        string connectionString, IEnumerable<KeyValuePair<string, string?>> keys, Action<IServiceCollection>? configure = null)
        where TContext : YafDbContext
    {
        using var background = Background<TContext>(connectionString, keys, configure);
        return await RunAsync(background).ConfigureAwait(true);
    }

    private async Task<long> RunAsync<TContext>(Instance<TContext> background)
        where TContext : YafDbContext
    {
        using var scope = background.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IReEncryption>().RunAsync(_ct).ConfigureAwait(true);
    }

    private async Task<long> CountRemainingAsync<TContext>(string connectionString, IEnumerable<KeyValuePair<string, string?>> keys)
        where TContext : YafDbContext
    {
        using var background = Background<TContext>(connectionString, keys);
        using var scope = background.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IReEncryption>().CountRemainingAsync(_ct).ConfigureAwait(true);
    }

    private Instance<TContext> Service<TContext>(string connectionString, IEnumerable<KeyValuePair<string, string?>> keys)
        where TContext : YafDbContext
        => new(connectionString, _tenant, keys, _time);

    private Instance<TContext> Background<TContext>(
        string connectionString, IEnumerable<KeyValuePair<string, string?>> keys, Action<IServiceCollection>? configure = null)
        where TContext : YafDbContext
        => new(connectionString, _tenant, keys, _time, services =>
        {
            AsBackground(services);
            configure?.Invoke(services);
        });

    // A database with the tables of the context, created as the migrator, whose default privileges grant the runtime role; its runtime
    // connection string.
    private async Task<string> DatabaseAsync<TContext>(
        IEnumerable<KeyValuePair<string, string?>> keys, Func<DbContextOptions<TContext>, IYafDbContextServices, TContext> create)
        where TContext : YafDbContext
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"rotation_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        using var migrator = new Instance<TContext>(database.MigratorConnectionString, _tenant, keys, _time);
        using var scope = migrator.CreateScope();
        var context = create(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<TContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        await using (context.ConfigureAwait(true))
        {
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
        }

        return database.RuntimeConnectionString;
    }

    private sealed class BadgeRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Badge, BadgeId, BadgeData, Badge.IMemento>(db, tracker)
    {
        protected override IQueryable<BadgeData> WithChildren(IQueryable<BadgeData> source) => source;
    }

    private sealed class CohortRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Cohort, CohortId, CohortData, Cohort.IMemento>(db, tracker)
    {
        protected override IQueryable<CohortData> WithChildren(IQueryable<CohortData> source) => source.Include(data => data.MentorRows);
    }

    private sealed class Once(Func<Task> action)
    {
        private int _ran;

        public Task RunAsync() => Interlocked.Exchange(ref _ran, 1) == 0 ? action() : Task.CompletedTask;
    }

    private sealed class InterleavingProtector(IFieldProtector inner, Once before) : IFieldProtector
    {
        public async Task ProtectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
        {
            await before.RunAsync().ConfigureAwait(true);
            await inner.ProtectAsync(rows, ct).ConfigureAwait(true);
        }

        public Task UnprotectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct) => inner.UnprotectAsync(rows, ct);
    }
}

[TypedId]
internal readonly partial record struct BadgeId;

// A soft-deletable aggregate with a secret member under the key ring.
internal sealed class Badge : AggregateRoot<BadgeId, Badge, Badge.IMemento>, IOriginator<Badge, Badge.IMemento>
{
    private string _code = string.Empty;

    private Badge(BadgeId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento, ISoftDeletableMemento
    {
        [SecretData]
        string Code { get; set; }
    }

    public static Badge Create(BadgeId id, string code) => new(id) { _code = code };

    public static Badge Restore(IMemento memento)
    {
        var badge = new Badge(BadgeId.From(memento.Id));
        badge.RestoreFrom(memento);
        return badge;
    }

    protected override void SnapshotCore(IMemento memento) => memento.Code = _code;

    protected override void RestoreCore(IMemento memento) => _code = memento.Code;
}

[MementoData]
internal sealed partial class BadgeData : Badge.IMemento;

// The context of the badges, whose table the test creates without a migration.
internal sealed class BadgeContext(DbContextOptions<BadgeContext> options, IYafDbContextServices services) : YafDbContext(options, services)
{
    public DbSet<BadgeData> Badges => Set<BadgeData>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BadgeData>(badge =>
        {
            badge.ToTable("badges");
            badge.Property(data => data.Id).ValueGeneratedNever();
            badge.Property(data => data.CodeProtected).HasMaxLength(64);
        });
        modelBuilder.ApplyYafModel(this);
    }
}
