using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

namespace YAF.Persistence.EfCore.PostgreSql.Migrator;

/// <summary>
/// Migrates the database of <typeparamref name="TContext"/> as the migrator role of <c>ConnectionStrings:&lt;name&gt;-migrator</c> (05 §9;
/// plan 0018, T33). It creates the database when it is missing, which needs <c>CREATEDB</c> on that role, and migrates under a session
/// advisory lock keyed by the database and context names, so two migrators started together apply each migration once. Then, still under
/// the lock, it installs the partition functions and creates the current and the next month, in UTC by the <see cref="TimeProvider"/>, of
/// each table partitioned by month (plan 0023, T37), grants the role named by <c>Postgres:Roles:&lt;name&gt;:Runtime</c> the rows of the
/// model's tables (T34), and fails when that role could get past row-level security or a tenant-owned table is not under it (T75). When
/// <c>Postgres:Roles:&lt;name&gt;:Maintenance</c> names a role, it fails when that role is a superuser, has <c>BYPASSRLS</c>, owns a table
/// or has a privilege on a table of the model, and otherwise grants it the partition functions and nothing else (plan 0023, T42); without
/// that key it grants the maintenance role nothing.
/// </summary>
/// <remarks>
/// Its context has the model, naming convention and provider options of the service's context and none of its interceptors: no tenant,
/// stamping, versioning or transaction-scope interceptor sees a migration. The lock lives in the database, so it is taken once the database
/// exists; a second migrator that finds the database created meanwhile goes on to the lock. Outside Development it refuses, before any
/// connection, a connection string that does not set <c>SSL Mode=VerifyFull</c> (05 §10; 09 §1; plan 0019, T6). Its composition root
/// reads the connection string and the runtime role from the configuration and passes them in, <see langword="null"/> when a key is missing
/// (10 §1 rule 1; plan 0020, T29); <c>connectionName</c> names the keys in its messages. With <c>Persistence:DisableRowLevelSecurity</c> on,
/// the isolation check warns about a tenant-owned table without row-level security instead of failing (plan 0020, T31, Q5).
/// </remarks>
internal sealed class PostgresDatabaseMigrator<TContext>(
    IServiceScopeFactory scopes,
    string? migratorConnectionString,
    string? runtimeRole,
    string? maintenanceRole,
    TimeProvider timeProvider,
    string connectionName,
    bool development,
    bool disableRowLevelSecurity,
    ILogger<PostgresDatabaseMigrator<TContext>> logger) : IDatabaseMigrator<TContext>
    where TContext : YafDbContext
{
    private const int CreateTries = 5;

    public async Task MigrateAsync(CancellationToken ct)
    {
        var key = $"ConnectionStrings:{connectionName}-migrator";
        var connection = new NpgsqlConnectionStringBuilder(
            migratorConnectionString is { Length: > 0 }
                ? migratorConnectionString
                : throw new InvalidOperationException($"{key} is missing."))
        {
            // The session holds the advisory lock; closing an unpooled connection ends the session, which releases it also after a failure.
            Pooling = false,
        };
        if (!development && connection.SslMode != SslMode.VerifyFull)
        {
            throw new InvalidOperationException($"{key} must set SSL Mode=VerifyFull outside Development.");
        }

        var database = connection.Database ?? throw new InvalidOperationException($"{key} names no database.");
        var roleKey = $"Postgres:Roles:{connectionName}:Runtime";
        var role = runtimeRole is { Length: > 0 }
            ? runtimeRole
            : throw new InvalidOperationException($"{roleKey} is missing.");

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var context = CreateContext(scope.ServiceProvider, connection.ConnectionString);
            await using (context.ConfigureAwait(false))
            {
                await CreateIfMissingAsync(context.GetService<IRelationalDatabaseCreator>(), database, ct).ConfigureAwait(false);
                await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
                try
                {
                    var command = new NpgsqlCommand("SELECT pg_advisory_lock($1)", (NpgsqlConnection)context.Database.GetDbConnection())
                    {
                        // The other migrator may be running its migrations: wait for it, as long as the caller lets us.
                        CommandTimeout = 0,
                        Parameters = { new() { Value = LockKey(database) } },
                    };
                    await using (command.ConfigureAwait(false))
                    {
                        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await context.Database.MigrateAsync(ct).ConfigureAwait(false);
                    await PartitionFunctions.InstallAndCreateMonthsAsync(
                            (NpgsqlConnection)context.Database.GetDbConnection(), timeProvider.GetUtcNow(), logger, ct)
                        .ConfigureAwait(false);
                    await RoleGrants.GrantAsync((NpgsqlConnection)context.Database.GetDbConnection(), context.Model, role, ct)
                        .ConfigureAwait(false);
                    await IsolationCheck.CheckAsync(
                            (NpgsqlConnection)context.Database.GetDbConnection(), context.Model, role, disableRowLevelSecurity, logger, ct)
                        .ConfigureAwait(false);
                    if (maintenanceRole is { Length: > 0 })
                    {
                        await RoleGrants.GrantMaintenanceAsync(
                                (NpgsqlConnection)context.Database.GetDbConnection(),
                                context.Model,
                                maintenanceRole,
                                $"Postgres:Roles:{connectionName}:Maintenance",
                                ct)
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    await context.Database.CloseConnectionAsync().ConfigureAwait(false);
                }
            }
        }
    }

    // The service's options with the migrator's connection string and a core extension without the service's interceptors. The model's
    // conventions are option extensions of their own and stay.
    private static TContext CreateContext(IServiceProvider services, string connectionString)
    {
        var serviceOptions = services.GetRequiredService<DbContextOptions<TContext>>();
        var extensions = new Dictionary<Type, IDbContextOptionsExtension>();
        foreach (var extension in serviceOptions.Extensions)
        {
            extensions[extension.GetType()] = extension switch
            {
                CoreOptionsExtension => new CoreOptionsExtension().WithApplicationServiceProvider(services),
                RelationalOptionsExtension relational => relational.WithConnectionString(connectionString),
                _ => extension,
            };
        }

        return ActivatorUtilities.CreateInstance<TContext>(services, new DbContextOptions<TContext>(extensions));
    }

    // Five tries with backoff on a transient failure. A role without CREATEDB fails at once: the migrator never asks for more.
    private async Task CreateIfMissingAsync(IRelationalDatabaseCreator creator, string database, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (!await creator.ExistsAsync(ct).ConfigureAwait(false))
                {
                    await creator.CreateAsync(ct).ConfigureAwait(false);
                }

                return;
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                throw new InvalidOperationException(
                    $"The database '{database}' is missing, and the migrator's role may not create it: creating it needs CREATEDB.",
                    exception);
            }
            catch (PostgresException exception)
                when (exception.SqlState is PostgresErrorCodes.DuplicateDatabase or PostgresErrorCodes.UniqueViolation)
            {
                // Another migrator created it between the check and the CREATE DATABASE.
                return;
            }
            catch (NpgsqlException exception) when (exception.IsTransient && attempt < CreateTries)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), timeProvider, ct).ConfigureAwait(false);
            }
        }
    }

    private static long LockKey(string database)
        => BinaryPrimitives.ReadInt64BigEndian(
            SHA256.HashData(Encoding.UTF8.GetBytes($"yaf.migrator/{database}/{typeof(TContext).FullName}")));
}
