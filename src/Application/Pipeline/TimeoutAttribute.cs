namespace YAF.Application.Pipeline;

/// <summary>
/// Declares how long a request may run: after <see cref="Seconds"/> the timeout step of the pipeline cancels it, and it fails with
/// <see cref="Errors.ApplicationErrors.RequestTimeout"/>. A request without the marker runs under the default <c>Yaf:Pipeline:DefaultTimeout</c>
/// (<see cref="PipelineOptions.DefaultTimeout"/>), and without a limit while that is unset.
/// </summary>
/// <remarks>The marker is not inherited: a derived request declares its own.</remarks>
/// <example>
/// <code language="csharp">
/// [Timeout(10)]
/// [RequiresPermission("sessions", "manage")]
/// public sealed record PublishSessionCommand(SessionId Id) : ICommand&lt;Result&gt;;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class TimeoutAttribute : Attribute
{
    // The longest limit, in seconds, that a timer can measure (Timer.MaxSupportedTimeout): about 49 days. PipelineOptions bounds its default the same.
    internal const int MaxSeconds = 4_294_967;

    /// <summary>Initializes a new instance.</summary>
    /// <param name="seconds">How many seconds the request may run; from 1 to 4 294 967 (about 49 days).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seconds"/> is zero, negative or above 4 294 967.</exception>
    public TimeoutAttribute(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seconds, MaxSeconds);
        Seconds = seconds;
    }

    /// <summary>Gets how many seconds the request may run.</summary>
    public int Seconds { get; }
}
