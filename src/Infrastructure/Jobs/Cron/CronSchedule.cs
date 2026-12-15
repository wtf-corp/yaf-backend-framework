using System.Diagnostics.CodeAnalysis;
using Cronos;

namespace YAF.Infrastructure.Jobs.Cron;

/// <summary>
/// A parsed cron expression and the instants it occurs at in a time zone (<c>07</c> §3). The expression has five fields (minute, hour, day
/// of month, month, day of week) or six with seconds first, and takes <c>*</c>, lists, ranges and steps in every field, <c>L</c>, <c>W</c>
/// and <c>?</c> in the day of month, <c>L</c>, <c>#</c> and <c>?</c> in the day of week, and the names <c>JAN</c>–<c>DEC</c> and
/// <c>SUN</c>–<c>SAT</c>. Jitter (<c>H</c>) and macros such as <c>@hourly</c> are refused.
/// </summary>
/// <remarks>
/// Daylight saving is handled in the zone given: an occurrence in the hour the clocks skip happens at the first instant after it, once; in
/// the hour that repeats, an expression with <c>*</c>, a range or a step in its second, minute or hour field occurs in both passes, any
/// other in the first only. An instance is immutable and can be shared.
/// </remarks>
/// <example>
/// <code>
/// var schedule = CronSchedule.Parse("0 */15 * * * *");
/// var next = schedule.Next(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw"));
/// </code>
/// </example>
public sealed class CronSchedule
{
    private readonly CronExpression _expression;

    private CronSchedule(CronExpression expression) => _expression = expression;

    /// <summary>Parses a cron expression of five fields, or six with seconds first.</summary>
    /// <param name="expression">The expression, for example <c>30 2 * * *</c>.</param>
    /// <returns>The schedule.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="expression"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The expression does not parse; the message says why.</exception>
    public static CronSchedule Parse(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return TryParse(expression, out var schedule, out var reason) ? schedule : throw new FormatException(reason);
    }

    /// <summary>Parses a cron expression of five fields, or six with seconds first, and says why when it does not parse.</summary>
    /// <param name="expression">The expression, for example <c>0 */15 * * * *</c>.</param>
    /// <param name="schedule">The schedule, or <see langword="null"/> when the expression does not parse.</param>
    /// <param name="reason">Why the expression does not parse, or <see langword="null"/> when it does.</param>
    /// <returns><see langword="true"/> when the expression parses.</returns>
    public static bool TryParse(
        string? expression, [NotNullWhen(true)] out CronSchedule? schedule, [NotNullWhen(false)] out string? reason)
    {
        schedule = null;
        var trimmed = expression?.Trim() ?? string.Empty;
        if (trimmed is ['@', ..])
        {
            reason = "Macros such as @hourly are not accepted; write the five or six fields.";
            return false;
        }

        var format = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length switch
        {
            5 => CronFormat.Standard,
            6 => CronFormat.IncludeSeconds,
            _ => (CronFormat?)null,
        };
        if (format is null)
        {
            reason = "A cron expression has five fields, or six with seconds first.";
            return false;
        }

        try
        {
            schedule = new CronSchedule(CronExpression.Parse(trimmed, format.Value));
            reason = null;
            return true;
        }
        catch (MissingSeedException)
        {
            reason = "Jitter (H) is not accepted; write the fields' values.";
        }
        catch (CronFormatException exception)
        {
            reason = exception.Message;
        }

        return false;
    }

    /// <summary>Gives the first occurrence strictly after an instant, read in a time zone.</summary>
    /// <param name="after">The instant; an occurrence at it is not returned.</param>
    /// <param name="zone">The time zone the expression is read in.</param>
    /// <returns>The next occurrence, with the zone's offset at that instant, or <see langword="null"/> when there is none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="zone"/> is <see langword="null"/>.</exception>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return _expression.GetNextOccurrence(after, zone, inclusive: false);
    }

    /// <summary>Gives the occurrences after one instant and up to another, read in a time zone, in order.</summary>
    /// <param name="after">The start; an occurrence at it is not returned.</param>
    /// <param name="until">The end; an occurrence at it is returned.</param>
    /// <param name="zone">The time zone the expression is read in.</param>
    /// <returns>The occurrences, each with the zone's offset at that instant; empty when there is none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="zone"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="until"/> is before <paramref name="after"/>.</exception>
    public IEnumerable<DateTimeOffset> Between(DateTimeOffset after, DateTimeOffset until, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentOutOfRangeException.ThrowIfLessThan(until, after);
        return _expression.GetOccurrences(after, until, zone, fromInclusive: false, toInclusive: true);
    }
}
