using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Repositories;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain.Specifications;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.Specifications;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.DataModel;

// The data model on PostgreSQL (05 §11): the generated data classes map every memento member, every member type and its nullable form
// survives a write and a read, and a specification over the memento's members is translated into the store query. Each test that needs
// the store stores its courses in a database of its own.
public sealed class DataModelTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly Currency s_euro = Currency.FromCode("EUR").Value;
    private static readonly Currency s_franc = Currency.FromCode("CHF").Value;
    private static readonly DateTimeOffset s_start = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    [Trait("Category", "Docker")]
    public async Task EveryMemberType_RoundTripsThroughTheStore()
    {
        var expected = WithEveryMember(CourseId.New());
        using var scope = new CourseScope(await SeedAsync(Course.Restore(expected)), _tenant);

        var actual = await LoadAsync(scope, CourseId.From(expected.Id));

        actual.Should().BeEquivalentTo(expected, options => options.Excluding(data => data.Version));
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task NullableMembers_RoundTripAsNull()
    {
        var id = CourseId.New();
        using var scope = new CourseScope(await SeedAsync(Course.Create(id, "Nulls")), _tenant);

        var actual = await LoadAsync(scope, id);

        actual.Should().BeEquivalentTo(new
        {
            Waitlist = (int?)null,
            PreviousTrack = (TrackId?)null,
            PreviousStatus = (CourseStatus?)null,
            AlternativeFormat = (CourseFormat?)null,
            SettlementCurrency = (Currency?)null,
            DeputyContact = (EmailAddress?)null,
            EarlyDiscount = (Percentage?)null,
            Deposit = (Money?)null,
            Rehearsal = (Period?)null,
            Holiday = (DateRange?)null,
        });
    }

    [Fact]
    public void GeneratedClass_ImplementsEveryMementoMember()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        var course = context.Model.FindEntityType(typeof(CourseData))!;
        var lessons = course.FindNavigation(nameof(CourseData.LessonRows))!.TargetEntityType;

        MappedMembers(course).Should().Contain(ScalarMembers(typeof(Course.IMemento)));
        lessons.ClrType.Should().Be<LessonData>();
        MappedMembers(lessons).Should().Contain(ScalarMembers(typeof(Lesson.IMemento)));
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task SpecificationOverTypedMember_TranslatesToSql()
    {
        var match = WithEveryMember(CourseId.New());
        using var scope = new CourseScope(await SeedAsync(Course.Restore(match), Course.Restore(WithEveryMember(CourseId.New()))), _tenant);
        var filter = SpecificationTranslator.Translate<Course.IMemento, CourseData>(
            new Where(course => course.Track == match.Track && course.Format == CourseFormat.Workshop));

        var query = scope.Context.Courses.Where(filter);
        var found = await query.Select(course => course.Id).ToListAsync(_ct);

        query.ToQueryString().Should().ContainAll("WHERE", "c.track = @", "c.format = 'workshop'");
        found.Should().Equal(match.Id);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task SpecificationAndOrNot_ReturnsTheMatchingRows()
    {
        var openWorkshop = With(CourseStatus.Open, CourseFormat.Workshop);
        var openLecture = With(CourseStatus.Open, CourseFormat.Lecture);
        var draftWorkshop = With(CourseStatus.Draft, CourseFormat.Workshop);
        var closedLecture = With(CourseStatus.Closed, CourseFormat.Lecture);
        using var scope = new CourseScope(await SeedAsync(openWorkshop, openLecture, draftWorkshop, closedLecture), _tenant);
        var open = new Where(course => course.Status == CourseStatus.Open);
        var workshop = new Where(course => course.Format == CourseFormat.Workshop);
        var closed = new Where(course => course.Status == CourseStatus.Closed);

        var courses = await new CourseQueries(scope.Context, scope.Tracker).MatchingAsync(open.And(workshop.Not()).Or(closed), _ct);

        courses.Select(course => course.Id).Should().BeEquivalentTo([openLecture.Id, closedLecture.Id]);
    }

    [Fact]
    public async Task SpecificationUnmappedMember_Throws()
    {
        using var scope = new CourseScope("Host=localhost;Database=never_opened", _tenant);

        var any = () => new CourseQueries(scope.Context, scope.Tracker).HasAsync(new Where(course => course.Lessons.Count > 0), _ct).AsTask();

        await any.Should().ThrowAsync<NotSupportedException>().WithMessage("*Lessons*");
    }

    // The data of a course whose every member, nullable ones included, has a value other than the default, and that has two lessons.
    private static CourseData WithEveryMember(CourseId id)
    {
        var data = new CourseData
        {
            Id = id.Value,
            Version = Guid.CreateVersion7(),
            Title = "Every member",
            Capacity = 40,
            Waitlist = 5,
            Track = TrackId.New(),
            PreviousTrack = TrackId.New(),
            Status = CourseStatus.Open,
            PreviousStatus = CourseStatus.Closed,
            Format = CourseFormat.Workshop,
            AlternativeFormat = CourseFormat.Lecture,
            Currency = s_franc,
            SettlementCurrency = s_euro,
            Contact = EmailAddress.Create(SyntheticData.Email(2, "course")).Value,
            DeputyContact = EmailAddress.Create(SyntheticData.Email(3, "course")).Value,
            Discount = Percentage.Create(12.5m).Value,
            EarlyDiscount = Percentage.Create(20).Value,
            Price = new Money(250.75m, s_franc),
            Deposit = new Money(50, s_euro),
            Schedule = Period.Create(s_start, s_start.AddHours(3)).Value,
            Rehearsal = Period.Create(s_start.AddDays(-1), s_start.AddDays(-1).AddHours(1)).Value,
            Enrolment = DateRange.Create(new(2026, 2, 1), new(2026, 2, 28)).Value,
            Holiday = DateRange.Create(new(2026, 2, 14), new(2026, 2, 15)).Value,
        };
        data.LessonRows.AddRange([
            new LessonData { Id = LessonId.New().Value, Topic = "First lesson" },
            new LessonData { Id = LessonId.New().Value, Topic = "Second lesson" }]);
        return data;
    }

    private static Course With(CourseStatus status, CourseFormat format)
    {
        var data = WithEveryMember(CourseId.New());
        data.Status = status;
        data.Format = format;
        return Course.Restore(data);
    }

    // The names of the scalar and complex properties EF Core maps on the entity type.
    private static IEnumerable<string> MappedMembers(IEntityType entityType)
        => entityType.GetProperties().Select(property => property.Name)
            .Concat(entityType.GetComplexProperties().Select(property => property.Name));

    // The members of the memento interface and of the interfaces it inherits, except its child collections, which map as navigations.
    private static IEnumerable<string> ScalarMembers(Type memento)
        => memento.GetInterfaces().Append(memento)
            .SelectMany(contract => contract.GetProperties())
            .Where(member => !member.PropertyType.IsGenericType || member.PropertyType.GetGenericTypeDefinition() != typeof(IList<>))
            .Select(member => member.Name);

    // Creates a database, migrates it as the migrator and stores the courses in it as the runtime role; returns the runtime role's
    // connection string.
    private async Task<string> SeedAsync(params Course[] courses)
    {
        var database = await RuntimeGrants.CreateDatabaseAsync(postgres, $"data_model_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        using var scope = new CourseScope(database.RuntimeConnectionString, _tenant);
        foreach (var course in courses)
        {
            await scope.Repository.AddAsync(course, _ct).ConfigureAwait(true);
        }

        await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);
        return database.RuntimeConnectionString;
    }

    // Reads the course in the scope and returns its snapshot, which holds the members that came back from the store.
    private async Task<CourseData> LoadAsync(CourseScope scope, CourseId id)
    {
        var course = await scope.Repository.FindAsync(id, _ct).ConfigureAwait(true);
        var data = new CourseData();
        course!.Snapshot(data);
        return data;
    }

    private sealed class Where(Expression<Func<Course.IMemento, bool>> expression) : Specification<Course.IMemento>
    {
        public override Expression<Func<Course.IMemento, bool>> ToExpression() => expression;
    }

    // A repository that exposes the specification queries of the repository base, as an app's intention-revealing methods use them.
    private sealed class CourseQueries(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker)
    {
        public ValueTask<IReadOnlyList<Course>> MatchingAsync(Specification<Course.IMemento> specification, CancellationToken ct)
            => ListAsync(specification, new Page(0, 10), ct);

        public ValueTask<bool> HasAsync(Specification<Course.IMemento> specification, CancellationToken ct) => AnyAsync(specification, ct);

        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
