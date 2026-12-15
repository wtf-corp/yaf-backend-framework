using Microsoft.Extensions.Options;

namespace YAF.Application.Scheduling;

/// <summary>
/// Computes a "not before" outside the quiet hours that <see cref="QuietHoursOptions"/> configure (<c>07</c> §2): a time inside the window
/// becomes the window's end, any other time stays as it is. Pass the result as <see cref="Jobs.JobOptions.NotBefore"/>. Registered as a
/// singleton by <see cref="YafApplicationBuilder.AddQuietHours"/>.
/// </summary>
/// <remarks>
/// The window is read on the wall clock of the configured zone. An end that a daylight-saving change skips becomes the first instant after
/// the change (an end of 02:30 on a night when clocks go from 02:00 to 03:00 is 03:00); an end that the change repeats is its first
/// occurrence after the given time.
/// </remarks>
public sealed class QuietHours
{
    private readonly TimeOnly _start;
    private readonly TimeOnly _end;
    private readonly TimeZoneInfo _zone;
    private readonly TimeProvider _time;

    /// <summary>Initializes the quiet hours from validated options.</summary>
    /// <param name="options">The window and its time zone.</param>
    /// <param name="time">The clock that <see cref="NotBefore()"/> reads.</param>
    /// <exception cref="InvalidOperationException">The start, the end or the time zone is missing.</exception>
    /// <exception cref="TimeZoneNotFoundException">The host does not know the time zone.</exception>
    public QuietHours(IOptions<QuietHoursOptions> options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        var value = options.Value;
        _start = value.Start ?? throw Missing("Start");
        _end = value.End ?? throw Missing("End");
        _zone = TimeZoneInfo.FindSystemTimeZoneById(value.TimeZone ?? throw Missing("TimeZone"));
        _time = time;
    }

    /// <summary>Gets the earliest time from now that is outside the quiet hours.</summary>
    /// <returns>Now, or the end of the window when now is inside it.</returns>
    public DateTimeOffset NotBefore() => NotBefore(_time.GetUtcNow());

    /// <summary>Gets the earliest time from <paramref name="at"/> that is outside the quiet hours.</summary>
    /// <param name="at">The time the work would run at.</param>
    /// <returns><paramref name="at"/>, or the end of the window, in UTC, when <paramref name="at"/> is inside it.</returns>
    /// <example>
    /// <code language="csharp">
    /// scheduler.Schedule(new SendSessionReminder(session.Id), new JobOptions(NotBefore: quietHours.NotBefore(session.StartsAt.AddHours(-1))));
    /// </code>
    /// </example>
    public DateTimeOffset NotBefore(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, _zone).DateTime;
        var time = TimeOnly.FromDateTime(local);
        var day = DateOnly.FromDateTime(local);
        DateOnly endDay;
        if (_start < _end ? time >= _start && time < _end : _start > _end && time < _end)
        {
            endDay = day;
        }
        else if (_start > _end && time >= _start)
        {
            endDay = day.AddDays(1);
        }
        else
        {
            return at;
        }

        var end = endDay.ToDateTime(_end);
        if (_zone.IsInvalidTime(end))
        {
            return FirstInstantAfter(end);
        }

        var offsets = _zone.IsAmbiguousTime(end) ? _zone.GetAmbiguousTimeOffsets(end) : [_zone.GetUtcOffset(end)];
        return offsets.Select(offset => new DateTimeOffset(end, offset).ToUniversalTime()).Where(instant => instant > at).Min();
    }

    // The first instant whose wall clock is after local, a time that a daylight-saving change skips: the change itself. It lies between local
    // read with the offset after the change and local read with the offset before it.
    private DateTimeOffset FirstInstantAfter(DateTime local)
    {
        var wall = new DateTimeOffset(local, TimeSpan.Zero);
        var low = wall - _zone.GetUtcOffset(local.AddDays(1));
        var high = wall - _zone.GetUtcOffset(local.AddDays(-1));
        while (high - low > TimeSpan.FromTicks(1))
        {
            var middle = low + ((high - low) / 2);
            if (TimeZoneInfo.ConvertTime(middle, _zone).DateTime > local)
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return high;
    }

    private static InvalidOperationException Missing(string key) =>
        new($"QuietHours:{key} is not configured. Add the section QuietHours with Start, End and TimeZone.");
}
