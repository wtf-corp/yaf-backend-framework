using Microsoft.EntityFrameworkCore;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Workers;

// 05 §2; plan 0032 "Schema and migration plan" (T52): the migration CourseLeases creates yaf_leases, which holds no tenant's data and is under
// no policy.
[Trait("Category", "Docker")]
public sealed class LeaseSchemaTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    // Whether row-level security is enabled and forced on yaf_leases, and how many policies it has; no row when there is no such table.
    private const string PolicyState =
        """
        SELECT concat_ws(' ', c.relrowsecurity::text, c.relforcerowsecurity::text, (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid))
        FROM pg_class c WHERE c.relname = 'yaf_leases'
        """;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Table_HasNoPolicy()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"leases_{Guid.CreateVersion7():N}", _ct);
        await using var source = NpgsqlDataSource.Create(database.MigratorConnectionString);
        await using var command = source.CreateCommand(PolicyState);

        var state = await command.ExecuteScalarAsync(_ct);

        state.Should().Be("false false 0");
    }

    [Fact]
    public void NoPendingModelChanges()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }
}
