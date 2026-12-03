namespace YAF.Persistence.EfCore.Migrator;

/// <summary>
/// Brings the database of <typeparamref name="TContext"/> to the current model: applies the pending migrations and whatever the provider
/// does with them (05 §9). <see cref="MigratorWorker{TDbContext}"/> runs it once in a service's migrator; services never migrate at startup.
/// </summary>
/// <typeparam name="TContext">The context whose database is migrated.</typeparam>
/// <remarks>A provider package registers the implementation, for example <c>YAF.Persistence.EfCore.PostgreSql</c>.</remarks>
public interface IDatabaseMigrator<TContext>
    where TContext : YafDbContext
{
    /// <summary>Migrates the database once.</summary>
    /// <param name="ct">Cancels the migration; the migrator then throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>A task that completes when the database is migrated.</returns>
    /// <exception cref="Exception">The database could not be migrated; the message names what failed, never a value.</exception>
    Task MigrateAsync(CancellationToken ct);
}
