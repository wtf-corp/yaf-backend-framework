using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Scheduling;
using YAF.Core.Results;

namespace YAF.Application.Registration;

/// <summary>
/// One cron job (<c>07</c> §3), as an assembly's <see cref="IHandlerRegistry"/> lists it: its type, its name, its default schedule and a
/// typed call of the job, so that the framework runs an occurrence without reflection.
/// </summary>
/// <remarks>
/// Created by the generated registry through <see cref="Create{TCronJob}"/> from the type's <see cref="CronJobAttribute"/>. A package that
/// brings a cron job of its own registers its registration as a service, beside the generated ones.
/// </remarks>
public sealed class CronJobRegistration
{
    private readonly Func<IServiceProvider, CronContext, CancellationToken, ValueTask<Result>> _invoke;

    private CronJobRegistration(
        Type cronJobType,
        string name,
        string? defaultSchedule,
        Func<IServiceProvider, CronContext, CancellationToken, ValueTask<Result>> invoke)
    {
        CronJobType = cronJobType;
        Name = name;
        DefaultSchedule = defaultSchedule;
        _invoke = invoke;
    }

    /// <summary>Gets the cron job type, registered as a scoped service of its own type.</summary>
    public Type CronJobType { get; }

    /// <summary>Gets the cron job's name, which finds its schedule under <c>Cron:Jobs:&lt;name&gt;</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the cron expression used when <c>Cron:Jobs:&lt;name&gt;</c> is not configured; <see langword="null"/> when there is none.</summary>
    public string? DefaultSchedule { get; }

    /// <summary>Lists <typeparamref name="TCronJob"/> as the cron job <paramref name="name"/>.</summary>
    /// <typeparam name="TCronJob">The cron job type, resolved from the scope by its own type.</typeparam>
    /// <param name="name">The cron job's name, as in its <see cref="CronJobAttribute"/>.</param>
    /// <param name="defaultSchedule">The cron expression used without configuration; <see langword="null"/> for none.</param>
    /// <returns>The registration.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space, or <paramref name="defaultSchedule"/> is empty or
    /// white space.</exception>
    /// <example>
    /// <code language="csharp">
    /// services.AddSingleton(CronJobRegistration.Create&lt;CloseFinishedSessions&gt;("catalog.close-finished-sessions", "0 */15 * * * *"));
    /// </code>
    /// </example>
    public static CronJobRegistration Create<TCronJob>(string name, string? defaultSchedule)
        where TCronJob : class, ICronJob
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (defaultSchedule is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(defaultSchedule);
        }

        return new CronJobRegistration(typeof(TCronJob), name, defaultSchedule, static (scope, context, ct) =>
            scope.GetRequiredService<TCronJob>().ExecuteAsync(context, ct));
    }

    /// <summary>Resolves the cron job from <paramref name="scope"/> and runs one occurrence.</summary>
    /// <param name="scope">The services of the occurrence's own scope.</param>
    /// <param name="context">The cron job's name, the occurrence and the tenant fan-out.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>The cron job's result.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public ValueTask<Result> InvokeAsync(IServiceProvider scope, CronContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(context);
        return _invoke(scope, context, ct);
    }
}
