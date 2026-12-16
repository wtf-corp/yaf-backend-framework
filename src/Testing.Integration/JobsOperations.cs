using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;

namespace YAF.Testing.Integration;

/// <summary>
/// Runs and lists the jobs of a host from a test (15 §3.2): every due job now, without waiting for the runners' poll interval, the pending
/// jobs of a type, and the parked ones. <c>factory.Jobs</c> gives it for the app of a
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}"/>.
/// </summary>
/// <remarks>
/// The lists hold the jobs of every tenant and of none, so a test picks its own by <see cref="JobInfo.Tenant"/>. Each read runs as the system
/// principal with origin <c>test</c>, in a scope of its own inside a cross-tenant elevation (reason <c>test</c>): the app records
/// <c>elevation.started</c> and <c>elevation.ended</c>. It blocks until the database has answered.
/// </remarks>
/// <example>
/// <code>
/// await client.As(user, tenant).PostAsync($"/api/v1/sessions/{id}/publish", null);   // the command schedules SendSessionReminder for tomorrow
///
/// app.Jobs.Scheduled&lt;SendSessionReminder&gt;().Should().ContainSingle(job => job.Tenant == tenant);
///
/// app.Clock.Advance(TimeSpan.FromDays(1));
/// await app.Jobs.RunDueAsync();
/// // assert what the job did
/// </code>
/// </example>
public sealed class JobsOperations
{
    private const string Origin = "test";

    private readonly JobsTestHooks _hooks;
    private readonly IServiceProvider _services;

    private JobsOperations(JobsTestHooks hooks, IServiceProvider services)
    {
        _hooks = hooks;
        _services = services;
    }

    /// <summary>Gets the parked jobs of every type, which are not tried again, oldest first, without their payloads; read from the database at
    /// each call.</summary>
    /// <example>
    /// <code>
    /// await app.Jobs.RunDueAsync();
    ///
    /// app.Jobs.Parked.Should().NotContain(job => job.Tenant == tenant);
    /// </code>
    /// </example>
    public IReadOnlyList<JobInfo> Parked => List(JobStatus.Parked);

    // The operations for the host whose services these are. Throws for a host that does not call AddYafJobs.
    internal static JobsOperations For(IServiceProvider hostServices) => new(Hooks(hostServices), hostServices);

    // The hooks AddYafJobs registers, for factory.Cron too.
    internal static JobsTestHooks Hooks(IServiceProvider hostServices) =>
        hostServices.GetService<JobsTestHooks>()
        ?? throw new InvalidOperationException("The host runs no jobs and no cron jobs: call AddYafJobs with UseJobs<TContext>().");

    /// <summary>Returns the pending jobs of type <typeparamref name="T"/>, oldest first, without their payloads: those that are due, those
    /// scheduled for later and those that wait for their next attempt. Read at each call.</summary>
    /// <typeparam name="T">The job type; the host has its handler.</typeparam>
    /// <returns>The jobs; empty when none is pending. The host's runners take a due job by themselves, so a job is certain to be listed only
    /// while it is not due.</returns>
    /// <exception cref="InvalidOperationException">The host has no handler of <typeparamref name="T"/>.</exception>
    /// <example>
    /// <code>
    /// app.Jobs.Scheduled&lt;SendSessionReminder&gt;().Should().ContainSingle(job => job.Tenant == tenant)
    ///     .Which.NotBefore.Should().Be(app.Clock.Now.AddDays(1));
    /// </code>
    /// </example>
    public IReadOnlyList<JobInfo> Scheduled<T>()
        where T : IJob
    {
        if (!_services.GetRequiredService<JobRegistry>().TryFind(typeof(T), out var entry))
        {
            throw new InvalidOperationException(
                $"The host has no handler of job type {typeof(T)}: call AddHandlersFrom with the assembly of its handler in AddYafJobs.");
        }

        return [.. List(JobStatus.Pending).Where(job => job.Name == entry.Name)];
    }

    /// <summary>Runs every due job of every queue, also the due jobs those jobs schedule, and waits until they have ended.</summary>
    /// <param name="ct">Cancels the wait; jobs that run go on.</param>
    /// <returns>How many runs ended during the call, failed ones included.</returns>
    /// <exception cref="InvalidOperationException">The host is not started, is a migrator or runs in the Production environment.</exception>
    /// <remarks>
    /// <para>The host's own runners work at the same time and may take a job as soon as it is committed. A job they ended before the call is
    /// not counted, nor is one that another host runs; a job they still run is awaited and counted. So assert what a job did, not the
    /// count.</para>
    /// <para>A failed job is due again only after its backoff, on the host's clock, so this call does not try it again. Do not call it from a
    /// job's handler: it would wait for that job.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// app.Clock.Advance(TimeSpan.FromDays(1));
    /// await app.Jobs.RunDueAsync();
    /// </code>
    /// </example>
    public Task<int> RunDueAsync(CancellationToken ct = default) => _hooks.RunDueAsync(ct);

    // Blocks, off the caller's synchronization context, since the lists are members without a task, as those of MessagingOperations.
    private IReadOnlyList<JobInfo> List(JobStatus status) => Task.Run(() => ListAsync(status)).GetAwaiter().GetResult();

    private async Task<IReadOnlyList<JobInfo>> ListAsync(JobStatus status)
    {
        var scope = _services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var context = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
            using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(context))
            {
                var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, CancellationToken.None)
                    .ConfigureAwait(false);
                await using (elevation.ConfigureAwait(false))
                {
                    return await scope.ServiceProvider.GetRequiredService<IJobAdmin>().ListAsync(status, int.MaxValue, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
        }
    }
}
