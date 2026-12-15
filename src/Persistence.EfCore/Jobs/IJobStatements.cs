namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// The statements on <c>yaf_jobs</c> that need SQL of the database provider (<c>07</c> §1): the job store of
/// <see cref="YafJobsPersistenceExtensions.UseJobs{TContext}"/> calls them on the unit-of-work context.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore.PostgreSql</c> for a context that implements <see cref="IJobsDbContext"/>, and registered by
/// <c>AddYafPostgres</c>. It works on the scope's jobs context and sees the rows the scope may see.
/// </remarks>
public interface IJobStatements
{
    /// <summary>
    /// Inserts the row at once, with one statement on the connection and in the transaction open on the context, unless a pending or running
    /// row of the same tenant and name holds its deduplication key. It does not flush the context's tracked changes, and a duplicate raises no
    /// error, so the transaction stays usable.
    /// </summary>
    /// <param name="row">The row to insert, with every column set as it is to be stored.</param>
    /// <returns><see langword="true"/> when the row was written; <see langword="false"/> when an open row holds its key and nothing was.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    bool TryInsert(JobRow row);
}
