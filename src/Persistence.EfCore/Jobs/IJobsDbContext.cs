namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// Opts a <see cref="YafDbContext"/> in to the store of jobs and cron occurrences (<c>05</c> §2, <c>07</c> §1, §3): the tables
/// <c>yaf_jobs</c> and <c>yaf_cron_occurrences</c>, written in the transaction of the unit of work that schedules a job.
/// </summary>
/// <remarks>
/// <see cref="YafModelBuilderExtensions.ApplyYafModel"/> maps <see cref="JobRow"/> and <see cref="CronOccurrenceRow"/> for a context that
/// implements this interface, and neither for another; the service's next <c>dotnet ef migrations add</c> creates the tables and the three
/// indexes of <c>yaf_jobs</c>. A job may have no tenant, so its row has no tenant filter; the job stores, the only readers of the table, name
/// the context's tenants in every statement outside an elevation. The migration calls <c>EnableYafRowLevelSecurity("yaf_jobs")</c> after
/// <c>CreateTable</c>: nothing checks that it did. <c>yaf_cron_occurrences</c> holds names and instants and has no policy. The interface
/// shows no set of rows: the service never reads or writes them itself. Implement it on the unit-of-work context.
/// </remarks>
/// <example>
/// <code language="csharp">
/// public sealed class CatalogDbContext(DbContextOptions&lt;CatalogDbContext&gt; options, IYafDbContextServices services)
///     : YafDbContext(options, services), IJobsDbContext;
/// </code>
/// </example>
public interface IJobsDbContext;
