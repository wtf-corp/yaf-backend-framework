using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// Every insert, update and delete of an audited entity writes one row to yaf_audit in the save's transaction (05 §7; 11 §2; plan 0023,
// T38). Each test runs as the runtime role, under row-level security, in a database of its own, through the repository base, and reads the
// rows back as the tenant.
[Trait("Category", "Docker")]
public sealed class AuditInterceptorTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();

    [Fact]
    public async Task Insert_WritesOneRowInTheSameTransaction()
    {
        using var instance = await StartAsync();
        var course = Course.Create(CourseId.New(), "Audited");

        var transaction = await SaveAsync(instance, (db, tracker) => new CourseRepository(db, tracker).AddAsync(course, _ct).AsTask(), commit: true);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        (row.Entity, row.EntityId, row.Operation, row.TenantId, row.XactId, row.OccurredAt)
            .Should().Be(("Course.IMemento", course.Id.Value, "insert", _tenant.Value, transaction, _clock.TimeProvider.GetUtcNow()));
        Change(row, "Title").Should().Be((null, "Audited"));
    }

    [Fact]
    public async Task Update_RecordsOldAndNew()
    {
        using var instance = await StartAsync();
        var course = Course.Create(CourseId.New(), "Before");
        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(course, _ct).AsTask(), _ct);

        await instance.SaveAsync((db, tracker) => ChangeAsync(new CourseRepository(db, tracker), course.Id, found => found.Rename("After")), _ct);

        var row = (await RowsAsync(instance))[1];
        row.Operation.Should().Be("update");
        Change(row, "Title").Should().Be(("Before", "After"));
        Members(row).Should().NotContain(nameof(CourseData.Capacity));
    }

    [Fact]
    public async Task Update_UnchangedProtectedMember_IsNotInChanges()
    {
        using var instance = await StartAsync();
        var learner = NewLearner(1);
        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);

        await instance.SaveAsync(
            async (db, tracker) =>
            {
                var repository = new LearnerRepository(db, tracker);
                var found = await repository.FindAsync(learner.Id, _ct).ConfigureAwait(true);
                await repository.UpdateAsync(WithFamilyName(found!, "Renamed-0001"), _ct).ConfigureAwait(true);
            },
            _ct);

        var members = Members((await RowsAsync(instance))[1]);
        members.Should().Contain(nameof(LearnerData.FamilyName)).And.NotContain([nameof(LearnerData.Email), nameof(LearnerData.Accommodation)]);
    }

    [Fact]
    public async Task Delete_WritesARow()
    {
        using var instance = await StartAsync();
        var course = Course.Create(CourseId.New(), "Deleted");
        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(course, _ct).AsTask(), _ct);

        await instance.SaveAsync(
            async (db, tracker) =>
            {
                var repository = new CourseRepository(db, tracker);
                await repository.RemoveAsync((await repository.FindAsync(course.Id, _ct).ConfigureAwait(true))!, _ct).ConfigureAwait(true);
            },
            _ct);

        var row = (await RowsAsync(instance))[1];
        (row.Entity, row.EntityId, row.Operation).Should().Be(("Course.IMemento", course.Id.Value, "delete"));
        Change(row, "Title").Should().Be(("Deleted", null));
    }

    [Fact]
    public async Task ChildChange_IsAudited()
    {
        using var instance = await StartAsync();
        var course = Course.Create(CourseId.New(), "Parent");
        var lesson = LessonId.New();
        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(course, _ct).AsTask(), _ct);

        await instance.SaveAsync((db, tracker) => ChangeAsync(new CourseRepository(db, tracker), course.Id, found => found.AddLesson(lesson, "Child")), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle(audit => audit.Entity == "Lesson.IMemento").Subject;
        (row.EntityId, row.Operation, row.TenantId).Should().Be((lesson.Value, "insert", _tenant.Value));
        Change(row, nameof(LessonData.Topic)).Should().Be((null, "Child"));
    }

    [Fact]
    public async Task NotAudited_WritesNothing()
    {
        using var instance = await StartNotesAsync();

        await instance.SaveAsync((db, _) => AddAsync(db, new NoteData { Id = Guid.CreateVersion7(), Count = 1 }), _ct);

        (await instance.ReadAsync((db, _) => db.Notes.CountAsync(_ct))).Should().Be(1);
        (await instance.ReadAsync((db, _) => db.AuditRows.CountAsync(_ct))).Should().Be(0);
    }

    [Fact]
    public async Task Audited_EntityThatIsNoAggregate_WritesARow()
    {
        using var instance = await StartNotesAsync();
        var tally = new TallyData { Id = Guid.CreateVersion7(), Count = 2 };

        await instance.SaveAsync((db, _) => AddAsync(db, tally), _ct);

        var row = (await instance.ReadAsync((db, _) => db.AuditRows.AsNoTracking().ToListAsync(_ct))).Should().ContainSingle().Subject;
        (row.Entity, row.EntityId, row.Operation).Should().Be((nameof(TallyData), tally.Id, "insert"));
        Change(row, nameof(TallyData.Count)).Should().Be((null, "2"));
    }

    [Fact]
    public async Task Rollback_LeavesNoRow()
    {
        using var instance = await StartAsync();

        await SaveAsync(instance, (db, tracker) => new CourseRepository(db, tracker).AddAsync(Course.Create(CourseId.New(), "Rolled back"), _ct).AsTask(), commit: false);

        (await RowsAsync(instance)).Should().BeEmpty();
    }

    [Fact]
    public async Task SecretMember_RecordsTheNameOnly()
    {
        using var instance = await StartAsync();

        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        JsonElement.Parse(row.Changes).GetProperty(nameof(LearnerData.RecoveryCode)).EnumerateObject().Should().BeEmpty();
        row.Changes.Should().NotContain("recovery-0001").And.NotContain("yaf1:test:").And.NotContain(nameof(LearnerData.RecoveryCodeProtected));
    }

    [Fact]
    public async Task ProtectedMember_RecordsCiphertextOnly()
    {
        using var instance = await StartAsync();

        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        var stored = await instance.ReadAsync((db, _) => db.Database.SqlQuery<string>($"SELECT email_protected AS \"Value\" FROM learners").SingleAsync(_ct));
        Change(row, nameof(LearnerData.Email)).Should().Be((null, stored));
        Change(row, nameof(LearnerData.Accommodation)).New.Should().StartWith("yaf1:s.");
        row.Changes.Should().NotContain("learner-0001").And.NotContain("step-free").And.NotContain(nameof(LearnerData.EmailProtected));
    }

    [Fact]
    public async Task ActorAndInitiator_AreRecorded()
    {
        var initiator = UserId.New();
        var correlation = CorrelationId.New();
        var context = FakeExecutionContext.ForSystem("audit-test", _tenant, initiator).WithCorrelation(correlation);
        using var instance = await StartAsync(services => services.AddSingleton<IExecutionContextAccessor>(context));

        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(Course.Create(CourseId.New(), "Acted"), _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        (row.Actor, row.Initiator, row.Origin, row.CorrelationId).Should().Be(("system:audit-test", $"user:{initiator.Value}", "test", correlation.Value));
    }

    // The rows are read for sealing under a transaction-level advisory lock, which a statement outside a transaction would release at
    // once (plan 0023, T43).
    [Fact]
    public async Task NextBatch_NoTransaction_IsRefused()
    {
        using var instance = await StartAsync();
        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(Course.Create(CourseId.New(), "Unsealed"), _ct).AsTask(), _ct);
        using var scope = instance.CreateScope();

        var read = () => scope.ServiceProvider.GetRequiredService<IAuditRowSource>().NextBatchAsync(100, _ct);

        (await read.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("has no transaction");
    }

    // The old and new value of a member of the row's changes, as JSON text, or null.
    private static (string? Old, string? New) Change(AuditRow row, string member)
    {
        var change = JsonElement.Parse(row.Changes).GetProperty(member);
        return (Text(change.GetProperty("old")), Text(change.GetProperty("new")));
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText(),
    };

    private static List<string> Members(AuditRow row) => [.. JsonElement.Parse(row.Changes).EnumerateObject().Select(member => member.Name)];

    private static Learner WithFamilyName(Learner learner, string familyName)
    {
        var data = new LearnerData();
        learner.Snapshot(data);
        data.FamilyName = familyName;
        return Learner.Restore(data);
    }

    private static Task AddAsync(NotesContext db, object entity)
    {
        db.Add(entity);
        return Task.CompletedTask;
    }

    private async Task ChangeAsync(CourseRepository repository, CourseId id, Action<Course> change)
    {
        var found = await repository.FindAsync(id, _ct).ConfigureAwait(true);
        change(found!);
        await repository.UpdateAsync(found!, _ct).ConfigureAwait(true);
    }

    // Runs the work and the save in a transaction of a new scope, then commits it or rolls it back; returns the id of the transaction.
    private async Task<long> SaveAsync(Instance<CourseContext> instance, Func<CourseContext, IAggregateTracker, Task> work, bool commit)
    {
        using var scope = instance.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CourseContext>();
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var transaction = await db.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using var disposeTransaction = transaction.ConfigureAwait(true);
            await work(db, scope.ServiceProvider.GetRequiredService<IAggregateTracker>()).ConfigureAwait(true);
            await db.SaveChangesAsync(_ct).ConfigureAwait(true);
            var id = await db.Database.SqlQuery<long>($"SELECT pg_current_xact_id()::text::bigint AS \"Value\"").SingleAsync(_ct).ConfigureAwait(true);
            await (commit ? transaction.CommitAsync(_ct) : transaction.RollbackAsync(_ct)).ConfigureAwait(true);
            return id;
        }).ConfigureAwait(true);
    }

    private Task<List<AuditRow>> RowsAsync(Instance<CourseContext> instance)
        => instance.ReadAsync((db, _) => db.AuditRows.AsNoTracking().OrderBy(row => row.XactId).ThenBy(row => row.Id).ToListAsync(_ct));

    private async Task<Instance<CourseContext>> StartAsync(Action<IServiceCollection>? configure = null)
        => new(
            (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString,
            _tenant,
            Instance<CourseContext>.NewRingKeys(),
            _clock.TimeProvider,
            configure);

    // A database of its own with the tables of NotesContext, created and written as the migrator: the test is about which rows are audited.
    private async Task<Instance<NotesContext>> StartNotesAsync()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"audit_{Guid.CreateVersion7():N}").ConfigureAwait(true);
        var instance = new Instance<NotesContext>(database.MigratorConnectionString, _tenant, Instance<NotesContext>.NewRingKeys(), _clock.TimeProvider);
        using var scope = instance.CreateScope();
        var context = new NotesContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<NotesContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        await using (context.ConfigureAwait(true))
        {
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
        }

        return instance;
    }

    private sealed class CourseRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker)
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}

// An aggregate's data class taken out of the audit trail.
[NotAudited("A test fixture whose changes the audit trail must not record.")]
internal sealed class NoteData : AggregateData
{
    public int Count { get; set; }
}

// An entity that is no aggregate's data, opted in to the audit trail.
[Audited]
internal sealed class TallyData : YAF.Domain.Mementos.ITenantOwnedMemento
{
    public Guid Id { get; set; }

    public Guid TenantId { get; set; }

    public int Count { get; set; }
}

// An audited context whose tables the test creates without a migration.
internal sealed class NotesContext(DbContextOptions<NotesContext> options, IYafDbContextServices services) : YafDbContext(options, services), IAuditDbContext
{
    public DbSet<NoteData> Notes => Set<NoteData>();

    public DbSet<TallyData> Tallies => Set<TallyData>();

    public DbSet<AuditRow> AuditRows => Set<AuditRow>();

    public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

    public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

    public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NoteData>().Property(data => data.Id).ValueGeneratedNever();
        modelBuilder.Entity<TallyData>().Property(data => data.Id).ValueGeneratedNever();
        modelBuilder.ApplyYafModel(this);
    }
}
