using Microsoft.EntityFrameworkCore;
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

        await HoldOpenWhileAsync(
            scope.ServiceProvider.GetRequiredService<CourseContext>(),
            () => instance.SaveAsync((db, _) => AddAsync(db, NewCourse("Committed")), _ct).WaitAsync(TimeSpan.FromSeconds(1), _ct));

        (await instance.ReadAsync((db, _) => db.AuditRows.CountAsync(_ct))).Should().Be(2);
    }

    // Saves a course in a transaction of the context, runs the other work while that transaction is open, then commits it.
    private Task HoldOpenWhileAsync(CourseContext held, Func<Task> other) => held.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        var open = await held.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
        await using var disposeOpen = open.ConfigureAwait(true);
        held.Courses.Add(NewCourse("Held open"));
        await held.SaveChangesAsync(_ct).ConfigureAwait(true);
        await other().ConfigureAwait(true);
        await open.CommitAsync(_ct).ConfigureAwait(true);
    });

    private static CourseData NewCourse(string title)
    {
        var data = new CourseData();
        Course.Create(CourseId.New(), title).Snapshot(data);
        return data;
    }

    private static Task AddAsync(CourseContext db, CourseData course)
    {
        db.Courses.Add(course);
        return Task.CompletedTask;
    }
}
