using System.ComponentModel.DataAnnotations;

namespace YAF.Application.Scheduling;

/// <summary>
/// The window in which <see cref="QuietHours"/> moves a time to the window's end, bound from the section <c>QuietHours</c> by
/// <see cref="YafApplicationBuilder.AddQuietHours"/> (<c>07</c> §2; <c>10</c> §2). Every key is required: there is no default window and no
/// default time zone. The window runs from <see cref="Start"/>, inclusive, to <see cref="End"/>, exclusive, on the wall clock of
/// <see cref="TimeZone"/>; a start after the end is a window over midnight, and a start equal to the end is an empty window.
/// </summary>
public sealed class QuietHoursOptions
{
    /// <summary>Gets or sets the local time the window starts at, inclusive (key <c>QuietHours:Start</c>), such as <c>22:00</c>. Required.</summary>
    [Required(ErrorMessage = "QuietHours:Start: required, a local time such as 22:00.")]
    public TimeOnly? Start { get; set; }

    /// <summary>Gets or sets the local time the window ends at, exclusive (key <c>QuietHours:End</c>), such as <c>07:00</c>. Required.</summary>
    [Required(ErrorMessage = "QuietHours:End: required, a local time such as 07:00.")]
    public TimeOnly? End { get; set; }

    /// <summary>
    /// Gets or sets the IANA time zone of <see cref="Start"/> and <see cref="End"/> (key <c>QuietHours:TimeZone</c>), such as
    /// <c>Europe/Berlin</c>. Required, and a zone the host knows.
    /// </summary>
    [Required(ErrorMessage = "QuietHours:TimeZone: required, an IANA time zone such as Europe/Berlin.")]
    [KnownQuietHoursTimeZone]
    public string? TimeZone { get; set; }
}
