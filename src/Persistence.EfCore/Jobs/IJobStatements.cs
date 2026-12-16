using YAF.Infrastructure.Jobs;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// The statements on <c>yaf_jobs</c> that need SQL of the database provider (<c>07</c> §1): the job store of
/// <see cref="YafJobsPersistenceExtensions.UseJobs{TContext}"/> calls them on the unit-of-work context.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore.PostgreSql</c> for a context that implements <see cref="IJobsDbContext"/>, and registered by
/// <c>AddYafPostgres</c>. It works on the scope's jobs context and sees the rows the scope may see: a claim reads rows of every tenant and of
/// none only inside an elevation.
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

    /// <summary>
    /// Claims due <c>pending</c> rows and <c>running</c> rows whose claim expired, of the claim's queue, in the order of <c>not_before</c>, then
    /// id, with one statement in a transaction of its own (<c>07</c> §1.1). Each is set <c>running</c> for the claim's holder until
    /// <paramref name="now"/> plus <see cref="JobClaim.Duration"/>, and its claim number grows by one; taking over an expired claim also adds
    /// one to its attempts. A row another transaction holds locked is skipped, so two concurrent claims never return the same row.
    /// </summary>
    /// <param name="claim">The holder, the queue, the batch size and the duration.</param>
    /// <param name="now">The time the rows are due against and the claim runs from.</param>
    /// <param name="ct">Cancels the claim.</param>
    /// <returns>At most <see cref="JobClaim.BatchSize"/> rows as claimed, in the order of <c>not_before</c>, then id.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="claim"/> is <see langword="null"/>.</exception>
    Task<IReadOnlyList<JobRow>> ClaimAsync(JobClaim claim, DateTimeOffset now, CancellationToken ct);
}
