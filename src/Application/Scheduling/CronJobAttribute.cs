namespace YAF.Application.Scheduling;

/// <summary>
/// Gives an <see cref="ICronJob"/> its stable name, which finds its schedule under <c>Cron:Jobs:&lt;name&gt;</c> and is recorded with each
/// of its occurrences (<c>07</c> §3). The job runs as <c>Principal.System("cron:&lt;name&gt;")</c>.
/// </summary>
/// <remarks>
/// A registered cron job needs configuration or a <see cref="DefaultSchedule"/>; the start fails otherwise. The marker is not inherited:
/// a derived cron job declares its own.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [CronJob("catalog.close-finished-sessions", DefaultSchedule = "0 */15 * * * *")]
/// internal sealed class CloseFinishedSessions(...) : ICronJob { … }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class CronJobAttribute : Attribute
{
    /// <summary>Initializes a new instance.</summary>
    /// <param name="name">The cron job's name, for example <c>catalog.close-finished-sessions</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    public CronJobAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the cron job's name.</summary>
    public string Name { get; }

    /// <summary>
    /// Gets the cron expression used when <c>Cron:Jobs:&lt;name&gt;</c> is not configured, such as <c>0 */15 * * * *</c>; five fields, or
    /// six with seconds. <see langword="null"/>, the default, when the schedule comes from configuration only.
    /// </summary>
    public string? DefaultSchedule { get; init; }
}
