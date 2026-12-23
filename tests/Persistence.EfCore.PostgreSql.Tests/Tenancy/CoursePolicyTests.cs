using Microsoft.EntityFrameworkCore;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Repositories;
using YAF.Core.Ids;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// The migrations CourseRowLevelSecurity, LearnerProtection, CourseAuditTrail, CourseEventStores, CourseMessaging, CourseJobs and
// CourseIdempotency (yaf_idempotency; plan 0038, T13) put the policy yaf_tenant on the tables of the test model, so the tests of this
// project run under row-level security as the runtime role (05 §4 item 2; plan 0018, T88). A month of a partitioned table carries no policy of its own and is not in the set, nor are yaf_security_events,
// yaf_cron_occurrences and yaf_leases, which are shared across tenants. yaf_jobs is shared too, and has the policy on tenant_id (plan 0032, T39).
[Trait("Category", "Docker")]
public sealed class CoursePolicyTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    [Control("S4")]
    public async Task TestModelTables_HaveThePolicy()
    {
        using var scope = new CourseScope(await CourseScope.SeedAsync(postgres, _tenant, Course.Create(CourseId.New(), "Course"), _ct), _tenant);

        var protectedTables = await scope.Context.Database
            .SqlQuery<string>(
                $"""
                SELECT c.relname::text AS "Value" FROM pg_class c JOIN pg_policy p ON p.polrelid = c.oid
                WHERE c.relrowsecurity AND c.relforcerowsecurity AND p.polname = 'yaf_tenant'
                """)
            .ToListAsync(_ct);

        protectedTables.Should().BeEquivalentTo([
            "courses", "lessons", "learners", "yaf_subject_keys", "yaf_audit", "yaf_audit_seals", "yaf_audit_checkpoints", "yaf_audit_anchor",
            "yaf_business_events", "yaf_outbox", "yaf_inbox", "yaf_inbox_dead", "yaf_jobs", "yaf_process_state", "yaf_idempotency",
        ]);
    }

    [Fact]
    [Control("S4")]
    public async Task RawSelect_WithoutTheSetting_ReturnsNothing()
    {
        var course = Course.Create(CourseId.New(), "Course");
        course.AddLesson(LessonId.New(), "Lesson");
        var connectionString = await CourseScope.SeedAsync(postgres, _tenant, course, _ct);
        var connection = new NpgsqlConnection(connectionString);
        await using var _ = connection.ConfigureAwait(true);
        await connection.OpenAsync(_ct);

        var visible = await CountAsync(connection);

        visible.Should().Be((0, 0));
    }

    // Counts the courses and the lessons with a command of its own, past EF Core and its interceptors, so no tenant setting is sent.
    private async Task<(long Courses, long Lessons)> CountAsync(NpgsqlConnection connection)
    {
        var command = new NpgsqlCommand("SELECT (SELECT count(*) FROM courses), (SELECT count(*) FROM lessons)", connection);
        await using (command.ConfigureAwait(true))
        {
            var reader = await command.ExecuteReaderAsync(_ct).ConfigureAwait(true);
            await using (reader.ConfigureAwait(true))
            {
                await reader.ReadAsync(_ct).ConfigureAwait(true);
                return (reader.GetInt64(0), reader.GetInt64(1));
            }
        }
    }
}
