using Microsoft.Extensions.Hosting;
using YAF.Application.Jobs;

namespace YAF.Testing;

/// <summary>
/// A job scheduler for application tests: records every job passed to <see cref="Schedule{T}"/> or
/// <see cref="ScheduleDetachedAsync{T}"/> with its options, in order, and runs nothing. There is no store and no unit of work behind it.
/// </summary>
/// <remarks>Refuses to be created in the Production environment. The fake is not thread-safe.</remarks>
/// <example>
/// <code>
/// var jobs = new RecordingJobScheduler();
/// var handler = new RemindOnSessionPublished(jobs);
///
/// await handler.HandleAsync(new SessionPublished(sessionId), ct);
///
/// jobs.Scheduled&lt;SendSessionReminder&gt;().Should().ContainSingle();
/// jobs.Scheduled()[0].Options!.DeduplicationKey.Should().Be(sessionId.ToString());
/// </code>
/// </example>
public sealed class RecordingJobScheduler : IJobScheduler
{
    private readonly List<(IJob Job, JobOptions? Options)> _scheduled = [];

    /// <summary>Creates a scheduler that has recorded no job.</summary>
    /// <param name="environment">The host's environment, when a host creates the fake; <see langword="null"/> in a unit test.</param>
    /// <exception cref="InvalidOperationException"><paramref name="environment"/> is Production.</exception>
    public RecordingJobScheduler(IHostEnvironment? environment = null)
    {
        if (environment?.IsProduction() == true)
        {
            throw new InvalidOperationException("RecordingJobScheduler is a test double and does not run in the Production environment.");
        }
    }

    /// <summary>Gets every job scheduled, in order, with the options it was scheduled with.</summary>
    /// <returns>The recorded jobs and their options; empty when none was scheduled.</returns>
    /// <remarks>A method, not a property, so that it can share its name with <see cref="Scheduled{T}"/>.</remarks>
    public IReadOnlyList<(IJob Job, JobOptions? Options)> Scheduled() => _scheduled.AsReadOnly();

    /// <summary>Gets the recorded jobs of type <typeparamref name="T"/>, in order.</summary>
    /// <typeparam name="T">The job type to select; jobs of a type derived from it are selected too.</typeparam>
    /// <returns>The jobs of type <typeparamref name="T"/>; empty when none was scheduled.</returns>
    public IReadOnlyList<T> Scheduled<T>()
        where T : IJob
        => [.. _scheduled.Select(s => s.Job).OfType<T>()];

    /// <summary>Records <paramref name="job"/> and <paramref name="options"/>.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <param name="job">The job to record.</param>
    /// <param name="options">The options to record; <see langword="null"/> is recorded as given.</param>
    /// <exception cref="ArgumentNullException"><paramref name="job"/> is <see langword="null"/>.</exception>
    public void Schedule<T>(T job, JobOptions? options = null)
        where T : IJob
    {
        ArgumentNullException.ThrowIfNull(job);
        _scheduled.Add((job, options));
    }

    /// <summary>Records <paramref name="job"/> and <paramref name="options"/>, as <see cref="Schedule{T}"/> does.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <param name="job">The job to record.</param>
    /// <param name="options">The options to record; <see langword="null"/> is recorded as given.</param>
    /// <param name="ct">Not observed: recording completes at once.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="job"/> is <see langword="null"/>.</exception>
    public ValueTask ScheduleDetachedAsync<T>(T job, JobOptions? options, CancellationToken ct)
        where T : IJob
    {
        Schedule(job, options);
        return ValueTask.CompletedTask;
    }
}
