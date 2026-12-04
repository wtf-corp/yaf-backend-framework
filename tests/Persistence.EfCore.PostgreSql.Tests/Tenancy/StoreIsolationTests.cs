using Microsoft.EntityFrameworkCore;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Repositories;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application.Authorization;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;
using YAF.Application.Validation;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// The tenant and transaction items of 05 §11 on the fixture model, each connected as the runtime role to a database the migrator set up:
// the query filter and row-level security each hide the rows of other tenants on their own (09 §1 S4), without a tenant nothing is seen or
// written (S2), and the settings travel with the first command of every transaction, the read-only ones included (plan 0018, T35).
[Trait("Category", "Docker")]
public sealed class StoreIsolationTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string InsertLesson =
        "INSERT INTO lessons (id, topic, course_id, tenant_id, created_at, created_by, modified_at, modified_by) "
        + "VALUES (gen_random_uuid(), 'Lesson', @course, @tenant, now(), gen_random_uuid(), now(), gen_random_uuid())";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private CourseId _course;

    [Fact]
    [Control("S4")]
    public async Task Filter_HidesOtherTenants()
    {
        var host = await SeededAsync();
        using var scope = host.Open(_tenant);

        var (visible, titles) = await InUnitOfWorkAsync(scope, async token =>
        {
            await scope.Context.Courses.CountAsync(token).ConfigureAwait(true);
            await IsolationHost.OpenThePolicyAsync(scope.Context, token).ConfigureAwait(true);
            return (await IsolationHost.CountCoursesAsync(scope.Context, token).ConfigureAwait(true),
                await scope.Context.Courses.Select(course => course.Title).ToListAsync(token).ConfigureAwait(true));
        });

        visible.Should().Equal("2");
        titles.Should().Equal("mine");
    }

    [Fact]
    [Control("S2")]
    public async Task NoTenant_SeesNothing()
    {
        var host = await SeededAsync();
        using var scope = host.Open(FakeExecutionContext.ForUser(UserId.New(), _tenant).WithoutTenant());

        var filtered = await scope.Context.Courses.CountAsync(_ct);
        var raw = await scope.Context.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM courses").SingleAsync(_ct);

        (filtered, raw).Should().Be((0, 0));
    }

    [Fact]
    [Control("S2")]
    [Control("S4")]
    public async Task RawSql_WithoutTheSettings_SeesNothingAndCannotInsert()
    {
        var host = await SeededAsync();
        using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync(_ct);
        using var count = new NpgsqlCommand("SELECT count(*) FROM courses", connection);
        using var insert = new NpgsqlCommand(InsertLesson, connection)
        {
            Parameters = { new("course", _course.Value), new("tenant", _tenant.Value) },
        };

        var visible = await count.ExecuteScalarAsync(_ct);
        var write = () => insert.ExecuteNonQueryAsync(_ct);

        visible.Should().Be(0L);
        (await write.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    [Control("S4")]
    public async Task ForeignTenantId_IsRefusedByThePolicy()
    {
        var host = await SeededAsync();
        using var scope = host.Open(_tenant);
        var own = 0;

        var insert = async () => await InUnitOfWorkAsync(scope, async token =>
        {
            own = await InsertLessonAsync(scope.Context, _course, _tenant, token).ConfigureAwait(true);
            return await InsertLessonAsync(scope.Context, _course, TenantId.New(), token).ConfigureAwait(true);
        }).ConfigureAwait(true);

        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        own.Should().Be(1);
    }

    [Fact]
    public async Task Elevation_WidensAndIsRecorded()
    {
        var host = await SeededAsync();
        using var scope = host.Open(FakeExecutionContext.ForSystem("test:isolation", _tenant));

        List<string> titles;
        await using (await scope.Get<ITenantElevation>().CrossTenantAsync("read every tenant", _ct))
        {
            titles = await scope.Context.Courses.Select(course => course.Title).ToListAsync(_ct);
        }

        titles.Should().BeEquivalentTo("mine", "theirs");
        scope.Events.Select(recorded => recorded.Type).Should().Equal(SecurityEventTypes.ElevationStarted, SecurityEventTypes.ElevationEnded);
    }

    [Fact]
    [Control("S2")]
    public async Task PooledConnection_NeverCarriesATenantOver()
    {
        var other = TenantId.New();
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        await host.SeedAsync(_tenant, "mine", _ct);
        await host.SeedAsync(other, "theirs", _ct);

        // One connection, which is not reset when it goes back to the pool, as behind a pooler in transaction mode.
        var pooled = $"{host.ConnectionString};Maximum Pool Size=1;No Reset On Close=true";

        var first = await TitlesAsync(host.Open(FakeExecutionContext.ForUser(UserId.New(), _tenant), pooled));
        var second = await TitlesAsync(host.Open(FakeExecutionContext.ForUser(UserId.New(), other), pooled));
        using var next = host.Open(FakeExecutionContext.ForUser(UserId.New(), other), pooled);
        var leftOver = await IsolationHost.CountCoursesAsync(next.Context, _ct);

        first.Should().Equal("mine");
        second.Should().Equal("theirs");
        leftOver.Should().Equal("0");
    }

    [Fact]
    public async Task QueryInATransaction_SendsOneCommand_AndASaveFirstSendsTwo()
    {
        var host = await SeededAsync();
        using var scope = host.Open(_tenant);
        using var counter = host.CountCommands();

        await InUnitOfWorkAsync(scope, token => new ValueTask<List<CourseData>>(scope.Context.Courses.ToListAsync(token)));
        var query = counter.Commands;
        using var saves = host.CountCommands();
        using (var writer = new CourseScope(host.ConnectionString, _tenant))
        {
            await writer.Repository.AddAsync(Course.Create(CourseId.New(), "Saved"), _ct);
            await writer.Context.SaveChangesAsync(_ct);
        }

        query.Should().ContainSingle().Which.Should().StartWith("SELECT set_config('yaf.tenant_ids'").And.Contain("FROM courses");
        saves.Commands.Should().HaveCount(2).And.Subject.First().Should().StartWith("SELECT set_config('yaf.tenant_ids'");
    }

    [Fact]
    public async Task RetriedUnitOfWork_SendsTheSettingsAgain()
    {
        var host = await SeededAsync();
        using var scope = host.Open(_tenant);
        var attempts = 0;

        var titles = await InUnitOfWorkAsync(scope, async token =>
        {
            var seen = await scope.Context.Courses.Select(course => course.Title).ToListAsync(token).ConfigureAwait(true);
            return ++attempts == 1 ? throw new NpgsqlException("Transient", new TimeoutException()) : seen;
        });

        attempts.Should().Be(2);
        titles.Should().Equal("mine");
    }

    [Fact]
    public async Task ValidatorRule_RunsReadOnlyWithTheTenantSet()
    {
        var host = await SeededAsync();
        using var scope = host.Open(_tenant);
        var validator = new EnrolmentValidator(scope.Context);

        var result = await validator.ValidateAsync(new Enrolment(_course), _ct);

        result.ShouldSucceed();
        validator.Seen.Should().Be($"on {_tenant.Value}");
    }

    [Fact]
    public async Task WriteInAQuery_IsRefused()
    {
        var host = await SeededAsync();
        using var scope = host.Open(_tenant);

        var write = async () => await scope.Get<IQueryTransaction>().ExecuteAsync(
            async token => Result.Success(await scope.Context.Courses
                .ExecuteUpdateAsync(setters => setters.SetProperty(course => course.Title, "Changed"), token).ConfigureAwait(true)),
            _ct).ConfigureAwait(true);

        (await write.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.ReadOnlySqlTransaction);
    }

    [Fact]
    public async Task Policy_EvaluatesTheSettingsOncePerQuery()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        await host.SeedAsync(_tenant, "mine", _ct, count: 200);
        using var scope = host.Open(_tenant);

        var plan = await InUnitOfWorkAsync(scope, async token =>
        {
            await scope.Context.Courses.CountAsync(token).ConfigureAwait(true);
            return await IsolationHost.ExplainCoursesAsync(scope.Context, token).ConfigureAwait(true);
        });

        plan.Should().Contain(line => line.Contains("rows=200", StringComparison.Ordinal))
            .And.Contain(line => line.Contains("InitPlan", StringComparison.Ordinal))
            .And.NotContain(line => line.Contains("current_setting", StringComparison.Ordinal));
    }

    // Runs the work in a unit of work of the scope, as a command runs, and returns its value.
    private static async Task<T> InUnitOfWorkAsync<T>(IsolationHost.Scope scope, Func<CancellationToken, ValueTask<T>> work)
    {
        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token => Result.Success(await work(token).ConfigureAwait(true)), TestContext.Current.CancellationToken).ConfigureAwait(true);
        return result.ShouldSucceed();
    }

    // Inserts a lesson of the course with the tenant through EF Core, so the interceptor sends the settings first.
    private static Task<int> InsertLessonAsync(CourseContext context, CourseId course, TenantId tenant, CancellationToken ct)
        => context.Database.ExecuteSqlRawAsync(
            InsertLesson, [new NpgsqlParameter("course", course.Value), new NpgsqlParameter("tenant", tenant.Value)], ct);

    // A database with a course of the test's tenant, _course, and one of another.
    private async Task<IsolationHost> SeededAsync()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true);
        _course = await host.SeedAsync(_tenant, "mine", _ct).ConfigureAwait(true);
        await host.SeedAsync(TenantId.New(), "theirs", _ct).ConfigureAwait(true);
        return host;
    }

    // The titles the scope's context sees in a query of its own; disposes the scope, which gives its connection back to the pool.
    private async Task<List<string>> TitlesAsync(IsolationHost.Scope scope)
    {
        using (scope)
        {
            return await scope.Context.Courses.Select(course => course.Title).ToListAsync(_ct).ConfigureAwait(true);
        }
    }

    // A request whose validator has a database rule.
    private sealed record Enrolment(CourseId Course);

    // Checks that the course exists, and keeps the access mode and the tenant settings its rule's database query ran with.
    private sealed class EnrolmentValidator : Validator<Enrolment>
    {
        public EnrolmentValidator(CourseContext context)
            => Rule(enrolment => enrolment.Course).MustAsync(
                async (course, ct) =>
                {
                    Seen = await context.Database
                        .SqlQuery<string>(
                            $"SELECT current_setting('transaction_read_only') || ' ' || current_setting('yaf.tenant_ids', true) AS \"Value\"")
                        .SingleAsync(ct).ConfigureAwait(true);
                    return await context.Courses.AnyAsync(data => data.Id == course.Value, ct).ConfigureAwait(true);
                },
                CourseErrors.Refused);

        public string? Seen { get; private set; }
    }
}
