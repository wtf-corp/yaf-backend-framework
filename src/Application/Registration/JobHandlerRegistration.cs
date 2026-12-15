using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Jobs;
using YAF.Core.Results;

namespace YAF.Application.Registration;

/// <summary>
/// One handler of one job type (<c>07</c> §1), as an assembly's <see cref="IHandlerRegistry"/> lists it: the job type, the handler type,
/// and a typed call of the handler, so that the job runner runs it without reflection.
/// </summary>
/// <remarks>
/// Created by the generated registry through <see cref="Create{TJob, THandler}"/>. A package that brings a job of its own registers its
/// registration as a service, beside the generated ones. The job's name comes from its <see cref="JobAttribute"/>.
/// </remarks>
public sealed class JobHandlerRegistration
{
    private readonly Func<IServiceProvider, IJob, JobContext, CancellationToken, ValueTask<Result>> _invoke;

    private JobHandlerRegistration(
        Type jobType,
        Type handlerType,
        Func<IServiceProvider, IJob, JobContext, CancellationToken, ValueTask<Result>> invoke)
    {
        JobType = jobType;
        HandlerType = handlerType;
        _invoke = invoke;
    }

    /// <summary>Gets the job type the handler runs.</summary>
    public Type JobType { get; }

    /// <summary>Gets the handler type, registered as a scoped service of its own type.</summary>
    public Type HandlerType { get; }

    /// <summary>Lists <typeparamref name="THandler"/> as the handler of <typeparamref name="TJob"/>.</summary>
    /// <typeparam name="TJob">The job type.</typeparam>
    /// <typeparam name="THandler">The handler type, resolved from the scope by its own type.</typeparam>
    /// <returns>The registration.</returns>
    /// <example>
    /// <code language="csharp">
    /// services.AddSingleton(JobHandlerRegistration.Create&lt;SendSessionReminder, SendSessionReminderHandler&gt;());
    /// </code>
    /// </example>
    public static JobHandlerRegistration Create<TJob, THandler>()
        where TJob : IJob
        where THandler : class, IJobHandler<TJob> =>
        new(typeof(TJob), typeof(THandler), static (scope, job, context, ct) =>
            job is TJob j
                ? scope.GetRequiredService<THandler>().HandleAsync(j, context, ct)
                : throw new ArgumentException($"The handler {typeof(THandler)} runs {typeof(TJob)}, not {job.GetType()}.", nameof(job)));

    /// <summary>Resolves the handler from <paramref name="scope"/> and runs it on <paramref name="job"/>.</summary>
    /// <param name="scope">The services of the job's own scope.</param>
    /// <param name="job">The job, of type <see cref="JobType"/>.</param>
    /// <param name="context">The job's id, name, queue and attempt.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>The handler's result.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="job"/> is not of type <see cref="JobType"/>.</exception>
    public ValueTask<Result> InvokeAsync(IServiceProvider scope, IJob job, JobContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        return _invoke(scope, job, context, ct);
    }
}
