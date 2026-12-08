using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Core.Ids;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// Writing an audit row takes no lock, so the writers of one tenant do not wait for each other on the audit trail (05 §7; ADR-0010; row M6
// exit of 18 §2; plan 0023, T38). The test runs as the runtime role in a database of its own.
[Trait("Category", "Docker")]
public sealed class AuditConcurrencyTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task TwoTransactionsOfOneTenant_NeitherWaits()
    {
        using var instance = new Instance<CourseContext>(
            (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString, _tenant, Instance<CourseContext>.NewRingKeys(), new TestClock().TimeProvider);
        using var scope = instance.CreateScope();
        var (held, other) = (NewCourse("Held open"), NewCourse("Committed"));

        await HoldOpenWhileAsync(instance, scope.ServiceProvider.GetRequiredService<CourseContext>(), held, other);

        await ShouldHaveOneRowPerCourseAsync(instance, held, other);
    }

    // A commit that took effect but whose acknowledgement was lost makes the execution strategy replay (plan 0025, research §1): after the
    // other transaction's commit the held one is rolled back and replayed; after the held one's commit it would be replayed over its own row.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoTransactionsOfOneTenant_CommitReplayed_CountsTwoRows(bool heldCommitLost)
    {
        var failure = new FailAfterCommit();
        using var instance = new Instance<CourseContext>(
            (await IsolationHost.CreateAsync(postgres, _ct)).ConnectionString, _tenant, Instance<CourseContext>.NewRingKeys(), new TestClock().TimeProvider,
            services => services.ConfigureDbContext<CourseContext>(options => options.AddInterceptors(failure)));
        using var scope = instance.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        var (held, other) = (NewCourse("Held open"), NewCourse("Committed"));
        failure.Arm(committed => ReferenceEquals(committed, context) == heldCommitLost);

        await HoldOpenWhileAsync(instance, context, held, other);

        failure.Thrown.Should().Be(1);
        await ShouldHaveOneRowPerCourseAsync(instance, held, other);
    }

    // Saves the held course in a transaction of the context, saves the other course in a transaction of its own while that one is open, then
    // commits the held one. Safe to replay: the courses are made once by the caller, the other save runs at most once, and a held commit
    // whose outcome was lost counts as done when its course is there.
    private Task HoldOpenWhileAsync(Instance<CourseContext> instance, CourseContext context, CourseData held, CourseData other)
    {
        var otherStarted = false;
        return context.Database.CreateExecutionStrategy().ExecuteInTransactionAsync(
            async ct =>
            {
                context.ChangeTracker.Clear();
                context.Courses.Add(held);
                await context.SaveChangesAsync(ct).ConfigureAwait(true);
                if (!otherStarted)
                {
                    otherStarted = true;
                    await SaveAsync(instance, other).WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(true);
                }
            },
            ct => instance.ReadAsync((db, _) => db.Courses.AnyAsync(course => course.Id == held.Id, ct)),
            _ct);
    }

    private async Task SaveAsync(Instance<CourseContext> instance, CourseData course)
    {
        using var scope = instance.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        var transaction = await context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
        await using var disposeTransaction = transaction.ConfigureAwait(true);
        context.Courses.Add(course);
        await context.SaveChangesAsync(_ct).ConfigureAwait(true);
        await transaction.CommitAsync(_ct).ConfigureAwait(true);
    }

    private async Task ShouldHaveOneRowPerCourseAsync(Instance<CourseContext> instance, CourseData held, CourseData other)
    {
        var entityIds = await instance.ReadAsync((db, _) => db.AuditRows.Select(row => row.EntityId).ToListAsync(_ct)).ConfigureAwait(true);
        entityIds.Should().HaveCount(2).And.BeEquivalentTo([held.Id, other.Id]);
    }

    private static CourseData NewCourse(string title)
    {
        var data = new CourseData();
        Course.Create(CourseId.New(), title).Snapshot(data);
        return data;
    }

    // Throws once, after a chosen context's transaction has committed, an exception Npgsql's execution strategy retries, as when the commit's
    // acknowledgement is lost (NpgsqlTransientExceptionDetector.ShouldRetryOn retries a TimeoutException; Npgsql.EntityFrameworkCore.PostgreSQL
    // 11.0.0).
    private sealed class FailAfterCommit : DbTransactionInterceptor
    {
        private Func<DbContext, bool>? _armed;

        public int Thrown { get; private set; }

        public void Arm(Func<DbContext, bool> which) => _armed = which;

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is null || _armed?.Invoke(eventData.Context) != true)
            {
                return Task.CompletedTask;
            }

            _armed = null;
            Thrown++;
            throw new TimeoutException("The commit's acknowledgement was lost (injected by the test).");
        }
    }
}
