using Microsoft.EntityFrameworkCore;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The migration of the test model creates its tables, as the migrator login, in a database the fixture creates; no test creates a schema
// otherwise (05 §9).
[Trait("Category", "Docker")]
public sealed class TestModelTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    [Fact]
    public async Task Migrate_CreatesTheFixtureTables()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseWithRolesAsync("test_model").ConfigureAwait(true);
        using var factory = new CourseContextFactory(database.MigratorConnectionString);
        await using var context = factory.CreateDbContext([]);

        await context.Database.MigrateAsync(cancellation).ConfigureAwait(true);

        var tables = await context.Database
            .SqlQuery<string>($"SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .ToListAsync(cancellation).ConfigureAwait(true);
        tables.Should().Contain(["courses", "lessons"]);
    }
}
