using Microsoft.EntityFrameworkCore;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// Until the migrator grants (plan 0018, T34, which deletes this helper), the fixtures grant the runtime role the tables after migrating,
// as the migrator login: the runtime role of CreateDatabaseWithRolesAsync may only connect.
internal static class RuntimeGrants
{
    // Creates a database with the two logins, migrates it as the migrator and, as the migrator, grants the runtime role reading and writing
    // the rows of every table in schema public, with the role name quoted as an identifier.
    public static async Task<YafTestDatabase> CreateDatabaseAsync(YafPostgreSqlFixture postgres, string name, CancellationToken ct)
    {
        var database = await postgres.CreateDatabaseWithRolesAsync(name).ConfigureAwait(true);
        using var factory = new CourseContextFactory(database.MigratorConnectionString);
        var context = factory.CreateDbContext([]);
        await using (context.ConfigureAwait(true))
        {
            await context.Database.MigrateAsync(ct).ConfigureAwait(true);

            // GRANT takes no parameter: the name goes in as one, in a setting of this session, and format's %I quotes it.
            await context.Database.OpenConnectionAsync(ct).ConfigureAwait(true);
            await context.Database.ExecuteSqlAsync($"SELECT set_config('yaf_test.runtime_role', {database.RuntimeRole}, false)", ct)
                .ConfigureAwait(true);
            // A command outside a transaction runs read-only (plan 0018, T31), so the grant runs in a transaction it commits.
            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(true);
                await using (transaction.ConfigureAwait(true))
                {
                    await context.Database.ExecuteSqlAsync(
                        $"""
                        DO $$ BEGIN
                            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', current_setting('yaf_test.runtime_role'));
                        END $$
                        """,
                        ct).ConfigureAwait(true);
                    await transaction.CommitAsync(ct).ConfigureAwait(true);
                }
            }).ConfigureAwait(true);
        }

        return database;
    }
}
