using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Testcontainers.PostgreSql;
using Xunit;

namespace YAF.Testing.Integration;

/// <summary>
/// One PostgreSQL container for the tests that share this fixture, typically an xUnit collection (15 §3.2). Each caller creates a database
/// of its own with <see cref="CreateDatabaseAsync"/>; the container is removed when the fixture is disposed.
/// </summary>
/// <remarks>
/// xUnit starts the container through <see cref="InitializeAsync"/> before the first test of the collection; Docker must be running. The
/// superuser's password is generated for each fixture and never leaves the connection strings this fixture returns. The server speaks TLS
/// with a certificate signed by a CA generated for each fixture, and every connection string this fixture returns sets
/// <c>SSL Mode=VerifyFull</c> and names that CA as its <c>Root Certificate</c>, as an app requires outside Development (05 §10).
/// </remarks>
/// <example>
/// <code>
/// [CollectionDefinition("PostgreSql")]
/// public sealed class PostgreSqlCollection : ICollectionFixture&lt;YafPostgreSqlFixture&gt;;
///
/// [Collection("PostgreSql")]
/// public sealed class SessionStoreTests(YafPostgreSqlFixture postgres)
/// {
///     [Fact]
///     public async Task Add_ThenFind_RestoresTheSession()
///     {
///         var connectionString = await postgres.CreateDatabaseAsync("session_store");
///         // …
///     }
/// }
/// </code>
/// </example>
public sealed class YafPostgreSqlFixture : IAsyncLifetime
{
    /// <summary>The container image: the current PostgreSQL release, pinned in this one place.</summary>
    public const string Image = "postgres:19";

    private readonly PostgreSqlTls _tls;
    private readonly PostgreSqlContainer _container;

    /// <summary>Creates the fixture: generates its certificates and configures its container, which <see cref="InitializeAsync"/>
    /// starts.</summary>
    public YafPostgreSqlFixture()
    {
        _tls = PostgreSqlTls.Create();
        _container = new PostgreSqlBuilder(Image)
            .WithPassword(RandomNumberGenerator.GetHexString(32, lowercase: true))
            .WithSsl(_tls.CertificatePath, _tls.KeyPath)
            .Build();
    }

    /// <summary>Gets the connection string of the container's default database, as the superuser, with <c>SSL Mode=VerifyFull</c> and the
    /// fixture's CA as its <c>Root Certificate</c>. Valid once the fixture has started.</summary>
    public string ConnectionString => new DbConnectionStringBuilder
    {
        ConnectionString = _container.GetConnectionString(),
        ["SSL Mode"] = "VerifyFull",
        ["Root Certificate"] = _tls.RootCertificatePath,
    }.ConnectionString;

    /// <summary>Creates a new, empty database in the container and returns its connection string, as the superuser.</summary>
    /// <param name="name">The database name: one to 63 of the characters <c>a</c>–<c>z</c>, <c>0</c>–<c>9</c> and <c>_</c>, unique
    /// within the container.</param>
    /// <returns>The connection string of the new database.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty, longer than 63 characters or has another character.</exception>
    /// <exception cref="InvalidOperationException">PostgreSQL refused to create the database, for example because the name is taken; the
    /// message carries the server's error.</exception>
    public async Task<string> CreateDatabaseAsync(string name)
    {
        ValidateName(name);
        await RunScriptAsync(name, $"CREATE DATABASE \"{name}\";").ConfigureAwait(false);
        return ConnectionStringFor(name, user: null, password: null);
    }

    /// <summary>
    /// Creates a new, empty database in the container with three login roles as in production (15 §3.2, 05 §4): a migrator that owns the
    /// database, and a runtime and a maintenance role that may only connect. None is a superuser or has <c>BYPASSRLS</c>, <c>CREATEDB</c>
    /// or <c>CREATEROLE</c>.
    /// </summary>
    /// <param name="name">The database name, under the rules of <see cref="CreateDatabaseAsync"/>. The roles are named after it with the
    /// suffixes <c>_migrator</c>, <c>_runtime</c> and <c>_maintenance</c>; a role name that would exceed 63 bytes keeps its first 54
    /// characters and ends in a hash of the whole.</param>
    /// <returns>The connection strings of the database as each role, with passwords generated for this call, and the names of the runtime
    /// and maintenance roles.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty, longer than 63 characters or has another character.</exception>
    /// <exception cref="InvalidOperationException">PostgreSQL refused to create the database or a role, for example because the name is
    /// taken; the message carries the server's error.</exception>
    public async Task<YafTestDatabase> CreateDatabaseWithRolesAsync(string name)
    {
        ValidateName(name);
        var migrator = RoleName(name, "_migrator");
        var runtime = RoleName(name, "_runtime");
        var maintenance = RoleName(name, "_maintenance");
        var migratorPassword = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var runtimePassword = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var maintenancePassword = RandomNumberGenerator.GetHexString(32, lowercase: true);

        // PUBLIC loses its default CONNECT and TEMPORARY on the database, so the runtime and maintenance roles have CONNECT and nothing
        // else. Since PostgreSQL 15 only the database's owner may create in schema public.
        await RunScriptAsync(
            name,
            $"""
            CREATE ROLE "{migrator}" LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '{migratorPassword}';
            CREATE ROLE "{runtime}" LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '{runtimePassword}';
            CREATE ROLE "{maintenance}" LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '{maintenancePassword}';
            CREATE DATABASE "{name}" OWNER "{migrator}";
            REVOKE ALL ON DATABASE "{name}" FROM PUBLIC;
            GRANT CONNECT ON DATABASE "{name}" TO "{runtime}";
            GRANT CONNECT ON DATABASE "{name}" TO "{maintenance}";
            """).ConfigureAwait(false);

        return new YafTestDatabase(ConnectionStringFor(name, migrator, migratorPassword), ConnectionStringFor(name, runtime, runtimePassword), runtime)
        {
            MaintenanceConnectionString = ConnectionStringFor(name, maintenance, maintenancePassword),
            MaintenanceRole = maintenance,
        };
    }

    /// <summary>Starts the container. xUnit calls this once, before the first test that uses the fixture.</summary>
    /// <returns>A task that completes when PostgreSQL accepts connections.</returns>
    /// <exception cref="InvalidOperationException">The host the container is reached at is not one the certificate names
    /// (<c>localhost</c>, <c>127.0.0.1</c> or <c>::1</c>), so <c>SSL Mode=VerifyFull</c> would refuse it.</exception>
    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync().ConfigureAwait(false);

        // Never a weaker SSL mode: a host the certificate does not name stops the start (research §11).
        if (!PostgreSqlTls.Names(_container.Hostname))
        {
            throw new InvalidOperationException(
                $"The test database's certificate names localhost, 127.0.0.1 and ::1, not the host '{_container.Hostname}' the container is reached at.");
        }
    }

    /// <summary>Stops and removes the container and deletes its certificates. xUnit calls this once, after the last test that uses the
    /// fixture.</summary>
    /// <returns>A task that completes when the container and the certificates are gone.</returns>
    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync().ConfigureAwait(false);
        _tls.Dispose();
    }

    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!name.All(static c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
        {
            throw new ArgumentException("A database name has only the characters a-z, 0-9 and _.", nameof(name));
        }

        // PostgreSQL truncates a longer name to 63 bytes with only a NOTICE; each allowed character is one byte.
        if (name.Length > 63)
        {
            throw new ArgumentException("A database name has at most 63 characters.", nameof(name));
        }
    }

    // Roles belong to the whole cluster: a capped name ends in a hash of the whole, so two long names with a common start stay apart.
    private static string RoleName(string name, string suffix)
    {
        var role = name + suffix;
        return role.Length <= 63 ? role : $"{role[..54]}_{Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(role)))[..8]}";
    }

    // psql runs each statement of the file in its own transaction, which CREATE DATABASE requires (research §9); ON_ERROR_STOP makes a
    // failed statement a non-zero exit code.
    private async Task RunScriptAsync(string name, string script)
    {
        var result = await _container.ExecScriptAsync($"\\set ON_ERROR_STOP on\n{script}\n").ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Creating database '{name}' failed: {result.Stderr}");
        }
    }

    private string ConnectionStringFor(string database, string? user, string? password)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = ConnectionString };
        builder["Database"] = database;
        if (user is not null)
        {
            builder["Username"] = user;
            builder["Password"] = password;
        }

        return builder.ConnectionString;
    }
}
