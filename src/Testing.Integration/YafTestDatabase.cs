namespace YAF.Testing.Integration;

/// <summary>
/// A test database with the two login roles of production (15 §3.2), as <see cref="YafPostgreSqlFixture.CreateDatabaseWithRolesAsync"/>
/// returns it: the migrator owns the database; the runtime role may only connect, is no superuser, has no <c>BYPASSRLS</c> and owns
/// nothing, so row-level security binds it.
/// </summary>
/// <remarks>
/// The runtime role gets no privilege on tables here: the migrator grants them after migrating. The passwords in both connection strings are
/// generated for each database and are valid only in the fixture's container.
/// </remarks>
/// <param name="MigratorConnectionString">The connection string of the database as the migrator, the role that owns it and runs the
/// migrations. It has no <c>CREATEDB</c>: the database exists already.</param>
/// <param name="RuntimeConnectionString">The connection string of the database as the runtime role, which the application connects
/// with.</param>
/// <param name="RuntimeRole">The name of the runtime role, at most 63 bytes, for the migrator's grants.</param>
public sealed record YafTestDatabase(string MigratorConnectionString, string RuntimeConnectionString, string RuntimeRole);
