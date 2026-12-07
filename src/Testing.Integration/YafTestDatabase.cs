namespace YAF.Testing.Integration;

/// <summary>
/// A test database with the three login roles of production (15 §3.2, 05 §4), as
/// <see cref="YafPostgreSqlFixture.CreateDatabaseWithRolesAsync"/> returns it: the migrator owns the database; the runtime and maintenance
/// roles may only connect, are no superusers, have no <c>BYPASSRLS</c> and own nothing, so row-level security binds them.
/// </summary>
/// <remarks>
/// Neither the runtime nor the maintenance role gets a privilege on tables or functions here: the migrator grants them after migrating.
/// The passwords in the connection strings are generated for each database and are valid only in the fixture's container.
/// </remarks>
/// <param name="MigratorConnectionString">The connection string of the database as the migrator, the role that owns it and runs the
/// migrations. It has no <c>CREATEDB</c>: the database exists already.</param>
/// <param name="RuntimeConnectionString">The connection string of the database as the runtime role, which the application connects
/// with.</param>
/// <param name="RuntimeRole">The name of the runtime role, at most 63 bytes, for the migrator's grants.</param>
public sealed record YafTestDatabase(string MigratorConnectionString, string RuntimeConnectionString, string RuntimeRole)
{
    /// <summary>Gets the connection string of the database as the maintenance role, which only the retention job connects with (05 §4).
    /// <see langword="null"/> when the record was built without it; <see cref="YafPostgreSqlFixture.CreateDatabaseWithRolesAsync"/>
    /// always sets it.</summary>
    public string? MaintenanceConnectionString { get; init; }

    /// <summary>Gets the name of the maintenance role, at most 63 bytes, for the migrator's grants. <see langword="null"/> when the record
    /// was built without it; <see cref="YafPostgreSqlFixture.CreateDatabaseWithRolesAsync"/> always sets it.</summary>
    public string? MaintenanceRole { get; init; }
}
