using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.Specifications;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// The repository base protects on add and update and unprotects on load (05 §3, §6; plan 0023, T28). Each test runs as the runtime role,
// under row-level security, in a database of its own, through one instance whose scopes share the ring keys; the stored text is read with
// SQL.
[Trait("Category", "Docker")]
public sealed class RepositoryProtectionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task AddThenFind_ReturnsClearValuesAndStoresCiphertext()
    {
        using var instance = await StartAsync();
        var learner = NewLearner(1);
        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);

        var found = await instance.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).FindAsync(learner.Id, _ct).AsTask());

        Clear(found!).Should().Be(Clear(learner));
        (await instance.ReadAsync((db, _) => StoredAsync(db))).Should().SatisfyRespectively(
            email => email.Should().StartWith("yaf1:s.").And.NotContain("learner-0001"),
            hash => hash.Should().StartWith("test:"),
            accommodation => accommodation.Should().StartWith("yaf1:s.").And.NotContain("step-free"),
            recoveryCode => recoveryCode.Should().StartWith("yaf1:test:").And.NotContain("recovery-0001"));
    }

    [Fact]
    public async Task Add_DataWithoutProtectedFields_ResolvesNoProtector()
    {
        using var instance = await StartAsync(services
            => services.AddScoped<IFieldProtector>(_ => throw new InvalidOperationException("The field protector was resolved.")));

        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(Course.Create(CourseId.New(), "Protection"), _ct).AsTask(), _ct);

        (await instance.ReadAsync((db, _) => db.Courses.CountAsync(_ct))).Should().Be(1);
    }

    [Fact]
    public async Task Add_ProtectedDataWithoutProtector_ThrowsAndStoresNothing()
    {
        using var instance = await StartAsync(services => services.RemoveAll<IFieldProtector>());

        var add = () => instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);

        await add.Should().ThrowAsync<InvalidOperationException>().WithMessage("*IFieldProtector*");
        (await instance.ReadAsync((db, _) => db.Learners.CountAsync(_ct))).Should().Be(0);
    }

    [Fact]
    public async Task Update_ChildWithPersonalMember_IsProtected()
    {
        using var instance = await StartCohortsAsync();
        var cohort = Cohort.Create(CohortId.New());
        await instance.SaveAsync((db, tracker) => new CohortRepository(db, tracker).AddAsync(cohort, _ct).AsTask(), _ct);

        await instance.SaveAsync(
            async (db, tracker) =>
            {
                var repository = new CohortRepository(db, tracker);
                var found = await repository.FindAsync(cohort.Id, _ct).ConfigureAwait(true);
                found!.AddMentor(MentorId.New(), EmailAddress.Create(SyntheticData.Email(1, "mentor")).Value);
                await repository.UpdateAsync(found, _ct).ConfigureAwait(true);
            },
            _ct);

        var stored = await instance.ReadAsync((db, _) => db.Database.SqlQuery<string>($"SELECT contact_protected AS \"Value\" FROM mentors").SingleAsync(_ct));
        stored.Should().StartWith("yaf1:test:").And.NotContain("mentor-0001");
        var reloaded = await instance.ReadAsync((db, tracker) => new CohortRepository(db, tracker).FindAsync(cohort.Id, _ct).AsTask());
        var data = new CohortData();
        reloaded!.Snapshot(data);
        data.MentorRows.Should().ContainSingle().Which.Contact.Value.Should().Be(SyntheticData.Email(1, "mentor"));
    }

    [Fact]
    public async Task ListAsync_UnprotectsEveryAggregateInOneBatch()
    {
        var batches = new ConcurrentQueue<int>();
        using var instance = await StartAsync(services => CountUnprotectBatches(services, batches));
        Learner[] learners = [NewLearner(1), NewLearner(2), NewLearner(3)];
        await instance.SaveAsync((db, tracker) => AddAllAsync(new LearnerRepository(db, tracker), learners), _ct);

        var found = await instance.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).MatchingAsync(l => l.DataSubjectId != Guid.Empty, _ct).AsTask());

        found.Select(Clear).Should().BeEquivalentTo(learners.Select(Clear));
        batches.Should().Equal(3);
    }

    [Fact]
    public async Task Update_UnchangedProtectedMember_KeepsCiphertext()
    {
        using var instance = await StartAsync();
        var learner = NewLearner(1);
        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        var before = await instance.ReadAsync((db, _) => StoredAsync(db));
        var modified = new List<string>();

        await instance.SaveAsync(
            async (db, tracker) =>
            {
                var repository = new LearnerRepository(db, tracker);
                await repository.UpdateAsync((await repository.FindAsync(learner.Id, _ct).ConfigureAwait(true))!, _ct).ConfigureAwait(true);
                db.ChangeTracker.DetectChanges();
                modified.AddRange(db.ChangeTracker.Entries<LearnerData>().Single().Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name));
            },
            _ct);

        (await instance.ReadAsync((db, _) => StoredAsync(db))).Should().Equal(before);
        modified.Should().Equal(nameof(LearnerData.Version));
    }

    [Fact]
    public async Task Update_ChangedProtectedMember_GetsNewCiphertext()
    {
        using var instance = await StartAsync();
        var learner = NewLearner(1);
        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        var before = await instance.ReadAsync((db, _) => StoredAsync(db));

        await instance.SaveAsync(
            async (db, tracker) =>
            {
                var repository = new LearnerRepository(db, tracker);
                var found = await repository.FindAsync(learner.Id, _ct).ConfigureAwait(true);
                await repository.UpdateAsync(WithEmail(found!, 2), _ct).ConfigureAwait(true);
            },
            _ct);

        var after = await instance.ReadAsync((db, _) => StoredAsync(db));
        after[0].Should().NotBe(before[0]);
        after[1].Should().NotBe(before[1]);
        after[2..].Should().Equal(before[2..]);
        var reloaded = await instance.ReadAsync((db, tracker) => new LearnerRepository(db, tracker).FindAsync(learner.Id, _ct).AsTask());
        Clear(reloaded!).Email.Should().Be(SyntheticData.Email(2, "learner"));
    }

    internal static Learner NewLearner(int index) => Learner.Create(
        LearnerId.New(),
        EmailAddress.Create(SyntheticData.Email(index, "learner")).Value,
        $"Learner-{index:D4}",
        "step-free access (synthetic)",
        $"recovery-{index:D4}");

    // The values of the learner as its snapshot holds them, and whether it is erased.
    internal static (string? Email, string FamilyName, string? Accommodation, string RecoveryCode, bool IsErased) Clear(Learner learner)
    {
        var data = new LearnerData();
        learner.Snapshot(data);
        return (data.Email?.Value, data.FamilyName, data.Accommodation, data.RecoveryCode, learner.IsErased);
    }

    // The stored text and hash of the one learner, in the order of its columns.
    private Task<List<string>> StoredAsync(CourseContext db) => db.Database.SqlQuery<string>(
        $"SELECT unnest(ARRAY[email_protected, email_hash, accommodation_protected, recovery_code_protected]) AS \"Value\" FROM learners").ToListAsync(_ct);

    private static Learner WithEmail(Learner learner, int index)
    {
        var data = new LearnerData();
        learner.Snapshot(data);
        data.Email = EmailAddress.Create(SyntheticData.Email(index, "learner")).Value;
        return Learner.Restore(data);
    }

    private async Task AddAllAsync(LearnerRepository repository, IEnumerable<Learner> learners)
    {
        foreach (var learner in learners)
        {
            await repository.AddAsync(learner, _ct).ConfigureAwait(true);
        }
    }

    // Wraps the context's field protector so that the number of rows of each unprotect call is recorded.
    private static void CountUnprotectBatches(IServiceCollection services, ConcurrentQueue<int> batches)
    {
        var registered = services.Single(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
        services.Remove(registered);
        services.AddScoped<IFieldProtector>(provider
            => new CountingProtector((IFieldProtector)ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!), batches));
    }

    private async Task<Instance<CourseContext>> StartAsync(Action<IServiceCollection>? configure = null)
        => new(
            (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString,
            _tenant,
            Instance<CourseContext>.NewRingKeys(),
            new TestClock().TimeProvider,
            configure);

    // A database of the test model with the tables of CohortContext beside it, created as the migrator, whose default privileges grant the
    // runtime role.
    private async Task<Instance<CohortContext>> StartCohortsAsync()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"protection_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        var ringKeys = Instance<CohortContext>.NewRingKeys();
        using (var migrator = new Instance<CohortContext>(database.MigratorConnectionString, _tenant, ringKeys, new TestClock().TimeProvider))
        {
            using var scope = migrator.CreateScope();
            var context = new CohortContext(
                scope.ServiceProvider.GetRequiredService<DbContextOptions<CohortContext>>(),
                scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
            await using (context.ConfigureAwait(true))
            {
                await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
            }
        }

        return new(database.RuntimeConnectionString, _tenant, ringKeys, new TestClock().TimeProvider);
    }

    // One instance of a service with the context, as an app registers it, for one tenant, with the ring keys and the clock it is given; also
    // its security event recorder. Each unit of work and each query runs in a scope of its own.
    internal sealed class Instance<TContext> : IDisposable, ISecurityEventRecorder
        where TContext : YafDbContext
    {
        private readonly ServiceProvider _services;
        private readonly ConcurrentQueue<SecurityEvent> _events = new();

        public Instance(
            string connectionString,
            TenantId tenant,
            IEnumerable<KeyValuePair<string, string?>> ringKeys,
            TimeProvider time,
            Action<IServiceCollection>? configure = null)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
            builder.Configuration.AddInMemoryCollection(ringKeys);
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
            builder.Services.AddSingleton(time);
            builder.Services.AddSingleton<ISecurityEventRecorder>(this);
            builder.Services.AddYafApplication(_ => { });
            builder.AddYafPostgres<TContext>("courses");
            configure?.Invoke(builder.Services);
            _services = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        // A generated key for each purpose of 09 §6, as TestKeys gives them, to share between instances.
        public static KeyValuePair<string, string?>[] NewRingKeys() => [.. KeyPurposes.All.SelectMany(purpose => new[]
        {
            KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", "test"),
        })];

        public void Record(SecurityEvent securityEvent) => _events.Enqueue(securityEvent);

        public IServiceScope CreateScope() => _services.CreateScope();

        // Runs the work in a transaction of a new scope's context, through its execution strategy, then saves and commits, as the unit of work
        // does.
        public async Task SaveAsync(Func<TContext, IAggregateTracker, Task> work, CancellationToken ct)
        {
            using var scope = _services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<TContext>();
            var tracker = scope.ServiceProvider.GetRequiredService<IAggregateTracker>();
            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(true);
                await using var disposeTransaction = transaction.ConfigureAwait(true);
                await work(context, tracker).ConfigureAwait(true);
                await context.SaveChangesAsync(ct).ConfigureAwait(true);
                await transaction.CommitAsync(ct).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }

        // Runs the work in a new scope, outside a transaction, as a query does.
        public async Task<T> ReadAsync<T>(Func<TContext, IAggregateTracker, Task<T>> work)
        {
            using var scope = _services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<TContext>(), scope.ServiceProvider.GetRequiredService<IAggregateTracker>())
                .ConfigureAwait(true);
        }

        public void Dispose() => _services.Dispose();
    }

    // The repository of the test model's protected aggregate, as an app writes one (05 §3).
    internal sealed class LearnerRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Learner, LearnerId, LearnerData, Learner.IMemento>(db, tracker), ILearnerRepository
    {
        public ValueTask<IReadOnlyList<Learner>> MatchingAsync(Expression<Func<Learner.IMemento, bool>> condition, CancellationToken ct)
            => ListAsync(new Where(condition), new Page(0, 10), ct);

        protected override IQueryable<LearnerData> WithChildren(IQueryable<LearnerData> source) => source;

        private sealed class Where(Expression<Func<Learner.IMemento, bool>> expression) : Specification<Learner.IMemento>
        {
            public override Expression<Func<Learner.IMemento, bool>> ToExpression() => expression;
        }
    }

    private sealed class CourseRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker)
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }

    private sealed class CohortRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Cohort, CohortId, CohortData, Cohort.IMemento>(db, tracker)
    {
        protected override IQueryable<CohortData> WithChildren(IQueryable<CohortData> source) => source.Include(data => data.MentorRows);
    }

    private sealed class CountingProtector(IFieldProtector inner, ConcurrentQueue<int> batches) : IFieldProtector
    {
        public Task ProtectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct) => inner.ProtectAsync(rows, ct);

        public Task UnprotectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
        {
            batches.Enqueue(rows.Count);
            return inner.UnprotectAsync(rows, ct);
        }
    }
}

[TypedId]
internal readonly partial record struct CohortId;

[TypedId]
internal readonly partial record struct MentorId;

// An aggregate whose child has a personal member: a mentor's contact address, under the key ring, since the child names no data subject.
internal sealed class Cohort : AggregateRoot<CohortId, Cohort, Cohort.IMemento>, IOriginator<Cohort, Cohort.IMemento>
{
    private readonly List<Mentor> _mentors = [];

    private Cohort(CohortId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento
    {
        IList<Mentor.IMemento> Mentors { get; }

        Mentor.IMemento NewMentor();
    }

    public static Cohort Create(CohortId id) => new(id);

    public static Cohort Restore(IMemento memento)
    {
        var cohort = new Cohort(CohortId.From(memento.Id));
        cohort.RestoreFrom(memento);
        return cohort;
    }

    public void AddMentor(MentorId id, EmailAddress contact) => _mentors.Add(Mentor.Create(id, contact));

    protected override void SnapshotCore(IMemento memento) => MementoCollections.Sync(memento.Mentors, _mentors, memento.NewMentor);

    protected override void RestoreCore(IMemento memento) => _mentors.AddRange(memento.Mentors.Select(Mentor.Restore));
}

internal sealed class Mentor : Entity<MentorId, Mentor, Mentor.IMemento>, IOriginator<Mentor, Mentor.IMemento>
{
    private EmailAddress _contact = null!;

    private Mentor(MentorId id)
        : base(id)
    {
    }

    [NoDataSubject("a mentor's contact is a test fixture's synthetic address, not one person's data")]
    internal interface IMemento : IOwnedEntityMemento
    {
        EmailAddress Contact { get; set; }
    }

    public static Mentor Create(MentorId id, EmailAddress contact) => new(id) { _contact = contact };

    public static Mentor Restore(IMemento memento)
    {
        var mentor = new Mentor(MentorId.From(memento.Id));
        mentor.RestoreFrom(memento);
        return mentor;
    }

    protected override void SnapshotCore(IMemento memento) => memento.Contact = _contact;

    protected override void RestoreCore(IMemento memento) => _contact = memento.Contact;
}

[MementoData]
internal sealed partial class CohortData : Cohort.IMemento;

[MementoData]
internal sealed partial class MentorData : Mentor.IMemento;

// The context of the cohorts, whose tables the test creates without a migration.
internal sealed class CohortContext(DbContextOptions<CohortContext> options, IYafDbContextServices services) : YafDbContext(options, services)
{
    public DbSet<CohortData> Cohorts => Set<CohortData>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CohortData>(cohort =>
        {
            cohort.Property(data => data.Id).ValueGeneratedNever();
            cohort.HasMany(data => data.MentorRows).WithOne().HasForeignKey("CohortId").IsRequired();
        });
        modelBuilder.Entity<MentorData>(mentor =>
        {
            mentor.ToTable("mentors");
            mentor.Property(data => data.Id).ValueGeneratedNever();
        });
        modelBuilder.ApplyYafModel(this);
    }
}
