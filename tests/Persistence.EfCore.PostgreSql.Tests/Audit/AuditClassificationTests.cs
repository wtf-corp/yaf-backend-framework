using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Security.Protection;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Persistence.EfCore.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// The values of an audit row's changes follow classification (05 §7, Values in changes; 11 §2, §5; plan 0023, T39): a personal member
// stored in clear is encrypted for the audit row, with the subject key of a data-subject-owned memento and with the encryption ring for a
// [NoDataSubject] one, also when it is mapped as a complex property (plan 0024, T12); a hash column is not recorded; an internal value is in
// clear.
[Trait("Category", "Docker")]
public sealed class AuditClassificationTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task StoredInClearMember_IsSubjectKeyEncryptedInChanges()
    {
        using var instance = await StartAsync();

        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        New(row, nameof(LearnerData.FamilyName)).Should().StartWith("yaf1:s.");
        row.Changes.Should().NotContain("Learner-0001");
    }

    [Fact]
    public async Task StoredInClearMemberOfNoDataSubjectMemento_IsRingEncryptedInChanges()
    {
        using var instance = await StartAsync();

        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(Course.Create(CourseId.New(), "Ringed"), _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        var value = new AuditValue("Course.IMemento.Contact", FieldProtection.KeyRing, row, subject: null, New(row, nameof(CourseData.Contact)));
        value.GetStored(0).Should().StartWith("yaf1:test:");
        await UnprotectAsync(instance, value);
        Encoding.UTF8.GetString(value.GetClear(0)!).Should().Be($"\"{SyntheticData.Email(1, "course")}\"");
    }

    [Fact]
    public async Task AfterSubjectKeyDestroyed_ChangesAreUnreadable()
    {
        using var instance = await StartAsync();
        var learner = NewLearner(1);
        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        var subject = DataSubjectId.From(learner.Id.Value);

        var before = await UnprotectAsync(instance, FamilyName(row, subject));
        (before.IsErased, Encoding.UTF8.GetString(before.GetClear(0)!)).Should().Be((false, "\"Learner-0001\""));

        await instance.SaveAsync((db, _) => db.GetService<ISubjectKeys>().DestroyAsync(subject, _ct), _ct);

        var after = await UnprotectAsync(instance, FamilyName(row, subject));
        (after.IsErased, after.GetClear(0)).Should().Be((true, null));
    }

    [Fact]
    public async Task StoredInClearComplexMember_IsSealed()
    {
        using var instance = await StartTenuresAsync();
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var tenure = Tenure.Create(TenureId.New(), Period.Create(start, start.AddDays(30)).Value);
        var data = new TenureData();
        tenure.Snapshot(data);

        await instance.SaveAsync((db, tracker) => new TenureRepository(db, tracker).AddAsync(tenure, _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        JsonElement.Parse(row.Changes).EnumerateObject().Select(member => member.Name).Should()
            .Contain(nameof(TenureData.Employment)).And.NotContain(name => name.StartsWith("Employment.", StringComparison.Ordinal));
        var value = new AuditValue("Tenure.IMemento.Employment", FieldProtection.KeyRing, row, subject: null, New(row, nameof(TenureData.Employment)));
        value.GetStored(0).Should().StartWith("yaf1:test:");
        await UnprotectAsync(instance, value);
        var clear = JsonElement.Parse(Encoding.UTF8.GetString(value.GetClear(0)!));
        (clear.GetProperty(nameof(Period.Start)).GetDateTimeOffset(), clear.GetProperty(nameof(Period.End)).GetDateTimeOffset())
            .Should().Be((data.Employment.Start, data.Employment.End));
    }

    [Fact]
    public async Task InternalMember_IsInClear()
    {
        using var instance = await StartAsync();

        await instance.SaveAsync((db, tracker) => new CourseRepository(db, tracker).AddAsync(Course.Create(CourseId.New(), "Plain"), _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        New(row, nameof(CourseData.Title)).Should().Be("Plain");
    }

    [Fact]
    public async Task HashColumn_IsNotRecorded()
    {
        using var instance = await StartAsync();

        await instance.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);

        var row = (await RowsAsync(instance)).Should().ContainSingle().Subject;
        JsonElement.Parse(row.Changes).EnumerateObject().Select(member => member.Name).Should()
            .Contain(nameof(LearnerData.Email)).And.NotContain(nameof(LearnerData.EmailHash));
    }

    [Fact]
    public async Task SaveChanges_StoredInClearMember_IsRefused()
    {
        using var instance = await StartAsync();

        var save = () => instance.SaveAsync(
            async (db, tracker) =>
            {
                await new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).ConfigureAwait(true);
                SaveSynchronously(db);
            },
            _ct);

        await save.Should().ThrowAsync<InvalidOperationException>().WithMessage("Learner.IMemento*SaveChangesAsync*");
        (await RowsAsync(instance)).Should().BeEmpty();
    }

    // The synchronous save the test is about, outside an async method.
    private static void SaveSynchronously(CourseContext db) => db.SaveChanges();

    private static AuditValue FamilyName(AuditRow row, DataSubjectId subject)
        => new("Learner.IMemento.FamilyName", FieldProtection.SubjectKey, row, subject, New(row, nameof(LearnerData.FamilyName)));

    private Task<AuditValue> UnprotectAsync<TContext>(Instance<TContext> instance, AuditValue value)
        where TContext : YafDbContext
        => instance.ReadAsync(async (db, _) =>
        {
            await db.GetService<IFieldProtector>().UnprotectAsync([new ProtectedRow(value, _tenant)], _ct).ConfigureAwait(true);
            return value;
        });

    private static string? New(AuditRow row, string member)
        => JsonElement.Parse(row.Changes).GetProperty(member).GetProperty("new").GetString();

    private Task<List<AuditRow>> RowsAsync<TContext>(Instance<TContext> instance)
        where TContext : YafDbContext, IAuditDbContext
        => instance.ReadAsync((db, _) => db.AuditRows.AsNoTracking().OrderBy(row => row.XactId).ThenBy(row => row.Id).ToListAsync(_ct));

    private async Task<Instance<CourseContext>> StartAsync()
        => new(
            (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString,
            _tenant,
            Instance<CourseContext>.NewRingKeys(),
            new TestClock().TimeProvider);

    // A database of its own with the tables of TenureContext, created and written as the migrator: the test is about the audit's changes.
    private async Task<Instance<TenureContext>> StartTenuresAsync()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"audit_{Guid.CreateVersion7():N}").ConfigureAwait(true);
        var instance = new Instance<TenureContext>(database.MigratorConnectionString, _tenant, Instance<TenureContext>.NewRingKeys(), new TestClock().TimeProvider);
        using var scope = instance.CreateScope();
        var context = new TenureContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<TenureContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        await using (context.ConfigureAwait(true))
        {
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
        }

        return instance;
    }

    private sealed class TenureRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Tenure, TenureId, TenureData, Tenure.IMemento>(db, tracker)
    {
        protected override IQueryable<TenureData> WithChildren(IQueryable<TenureData> source) => source;
    }

    private sealed class CourseRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker)
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }

    // One sealed value of an audit row, as the field protector reads it: under the member's field id, with the audit row's id as the row id.
    private sealed class AuditValue(string fieldId, FieldProtection protection, AuditRow row, DataSubjectId? subject, string? stored)
        : IProtectedData
    {
        private byte[]? _clear;
        private string? _stored = stored;

        public IReadOnlyList<ProtectedField> ProtectedFields { get; } = [new(fieldId, protection, Searchable: false)];

        public Guid RowId => row.Id;

        public DataSubjectId? DataSubject => subject;

        public bool IsErased { get; private set; }

        public byte[]? GetClear(int field) => _clear;

        public void SetClear(int field, byte[]? value) => _clear = value;

        public string? GetStored(int field) => _stored;

        public void SetStored(int field, string? value) => _stored = value;

        public string? GetHash(int field) => null;

        public void SetHash(int field, string? value)
        {
        }

        public void MarkErased() => IsErased = true;
    }
}

[TypedId]
internal readonly partial record struct TenureId;

// An aggregate whose personal member stored in clear is a period, which the data model maps as a complex property.
internal sealed class Tenure : AggregateRoot<TenureId, Tenure, Tenure.IMemento>, IOriginator<Tenure, Tenure.IMemento>
{
    private Period _employment = null!;

    private Tenure(TenureId id)
        : base(id)
    {
    }

    [NoDataSubject("a tenure is a test fixture's synthetic period, not one person's data")]
    internal interface IMemento : IAggregateMemento
    {
        [PersonalData(PersonalDataCategory.Identity)]
        [StoredInClear("the test model keeps a personal member mapped as a complex property in clear")]
        Period Employment { get; set; }
    }

    public static Tenure Create(TenureId id, Period employment) => new(id) { _employment = employment };

    public static Tenure Restore(IMemento memento)
    {
        var tenure = new Tenure(TenureId.From(memento.Id));
        tenure.RestoreFrom(memento);
        return tenure;
    }

    protected override void SnapshotCore(IMemento memento) => memento.Employment = _employment;

    protected override void RestoreCore(IMemento memento) => _employment = memento.Employment;
}

[MementoData]
internal sealed partial class TenureData : Tenure.IMemento;

// An audited context of the tenures, whose tables the test creates without a migration; keeping subject keys gives it the field protector.
internal sealed class TenureContext(DbContextOptions<TenureContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), IAuditDbContext, ISubjectKeysDbContext
{
    public DbSet<TenureData> Tenures => Set<TenureData>();

    public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();

    public DbSet<AuditRow> AuditRows => Set<AuditRow>();

    public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

    public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

    public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TenureData>().Property(data => data.Id).ValueGeneratedNever();
        modelBuilder.ApplyYafModel(this);
    }
}
