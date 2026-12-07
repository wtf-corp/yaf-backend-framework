using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// The sealer reads only audit rows below its snapshot's xmin, in (xact_id, id) order, under a transaction-level advisory lock (05 §7, Hash
// chain; research §2; plan 0023, T43). A snapshot's xmin is held back by a transaction open anywhere on the server, so the class has a
// container of its own; each test runs as the runtime role in a database of its own, for a tenant of its own.
[Trait("Category", "Docker")]
public sealed class CommitSafeOrderTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const int MaxRows = 100;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task NextBatch_LongTransactionOpen_StopsBeforeIt()
    {
        using var instance = await NewInstanceAsync();
        var before = await SaveCourseAsync(instance, "Before");
        IReadOnlyList<AuditRow> batch = [];

        await HoldOpenAsync(instance, held => held.Courses.Add(NewCourse("Held open")), async () =>
        {
            await SaveCourseAsync(instance, "After").ConfigureAwait(true);
            batch = await NextBatchAsync(instance).ConfigureAwait(true);
        });

        batch.Select(row => row.EntityId).Should().Equal(before);
    }

    [Fact]
    public async Task NextBatch_OrdersByTransactionThenId()
    {
        using var instance = await NewInstanceAsync();
        var first = NewCourse("Begun first, saved last");
        var second = NewCourse("Begun second, saved first");
        await HoldOpenAsync(instance, held => held.Courses.Add(first), () => SaveAsync(instance, second), assignIdFirst: true);
        await SaveAsync(instance, NewCourse("Same transaction 1"), NewCourse("Same transaction 2"));
        var expected = (await AllRowsAsync(instance)).OrderBy(row => row.XactId).ThenBy(row => row.Id.ToString("N"), StringComparer.Ordinal);

        var batch = await NextBatchAsync(instance);

        batch.Select(row => row.Id).Should().Equal(expected.Select(row => row.Id));
        batch.Select(row => row.EntityId).Take(2).Should().Equal(first.Id, second.Id);
    }

    [Fact]
    public async Task NextBatch_SkipsSealedRows()
    {
        using var instance = await NewInstanceAsync();
        var sealedCourse = await SaveCourseAsync(instance, "Sealed");
        var unsealed = await SaveCourseAsync(instance, "Unsealed");
        var sealedRow = (await AllRowsAsync(instance)).Single(row => row.EntityId == sealedCourse);
        await instance.SaveAsync((db, _) => AddSealAsync(db, sealedRow), _ct);

        var batch = await NextBatchAsync(instance);

        batch.Select(row => row.EntityId).Should().Equal(unsealed);
    }

    [Fact]
    public async Task NextBatch_SecondInstanceWhileLocked_GetsNothing()
    {
        using var instance = await NewInstanceAsync();
        var course = await SaveCourseAsync(instance, "Waiting");
        using var holder = instance.CreateScope();
        IReadOnlyList<AuditRow> held = [];
        IReadOnlyList<AuditRow> second = [];

        await InTransactionAsync(holder, async source =>
        {
            held = await source.NextBatchAsync(MaxRows, _ct).ConfigureAwait(true);
            second = await NextBatchAsync(instance).ConfigureAwait(true);
        });

        (held.Select(row => row.EntityId), second).Should().BeEquivalentTo((new[] { course }, Array.Empty<AuditRow>()));
    }

    private static CourseData NewCourse(string title)
    {
        var data = new CourseData();
        Course.Create(CourseId.New(), title).Snapshot(data);
        return data;
    }

    private static Task AddSealAsync(CourseContext db, AuditRow row)
    {
        db.AuditSeals.Add(new AuditSealRow
        {
            AuditId = row.Id,
            OccurredAt = row.OccurredAt,
            TenantId = row.TenantId,
            Sequence = 1,
            PrevHash = new string('0', 64),
            Hash = new string('1', 64),
        });
        return Task.CompletedTask;
    }

    private async Task<Instance<CourseContext>> NewInstanceAsync() => new(
        (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString, _tenant, Instance<CourseContext>.NewRingKeys(), new TestClock().TimeProvider);

    // Saves one course in a transaction of its own; returns its id, the entity id of its audit row.
    private async Task<Guid> SaveCourseAsync(Instance<CourseContext> instance, string title)
    {
        var course = NewCourse(title);
        await SaveAsync(instance, course).ConfigureAwait(true);
        return course.Id;
    }

    // Saves the courses in one transaction.
    private Task SaveAsync(Instance<CourseContext> instance, params CourseData[] courses) => instance.SaveAsync(
        (db, _) =>
        {
            db.Courses.AddRange(courses);
            return Task.CompletedTask;
        },
        _ct);

    private Task<List<AuditRow>> AllRowsAsync(Instance<CourseContext> instance)
        => instance.ReadAsync((db, _) => db.AuditRows.AsNoTracking().ToListAsync(_ct));

    // Reads the next batch in a transaction of a new scope, as the sealer does, and rolls it back.
    private async Task<IReadOnlyList<AuditRow>> NextBatchAsync(Instance<CourseContext> instance)
    {
        using var scope = instance.CreateScope();
        IReadOnlyList<AuditRow> batch = [];
        await InTransactionAsync(scope, async source => batch = await source.NextBatchAsync(MaxRows, _ct).ConfigureAwait(true)).ConfigureAwait(true);
        return batch;
    }

    // Runs the work with the scope's row source in a transaction of the scope's context, through its execution strategy, then rolls it back.
    private Task InTransactionAsync(IServiceScope scope, Func<IAuditRowSource, Task> work)
    {
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        return context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var transaction = await context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using var disposeTransaction = transaction.ConfigureAwait(true);
            await work(scope.ServiceProvider.GetRequiredService<IAuditRowSource>()).ConfigureAwait(true);
        });
    }

    // Opens a transaction in a scope of its own (taking its transaction id at once when asked), saves what the change adds, runs the other
    // work while that transaction is open, then commits it.
    private async Task HoldOpenAsync(Instance<CourseContext> instance, Action<CourseContext> change, Func<Task> other, bool assignIdFirst = false)
    {
        using var scope = instance.CreateScope();
        var held = scope.ServiceProvider.GetRequiredService<CourseContext>();
        await held.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var open = await held.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using var disposeOpen = open.ConfigureAwait(true);
            if (assignIdFirst)
            {
                await held.Database.ExecuteSqlAsync($"SELECT pg_current_xact_id()", _ct).ConfigureAwait(true);
                await other().ConfigureAwait(true);
                change(held);
                await held.SaveChangesAsync(_ct).ConfigureAwait(true);
            }
            else
            {
                change(held);
                await held.SaveChangesAsync(_ct).ConfigureAwait(true);
                await other().ConfigureAwait(true);
            }

            await open.CommitAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }
}
