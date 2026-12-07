namespace YAF.Application.BusinessEvents;

/// <summary>
/// Records a business milestone, such as <c>registration.confirmed</c>, for analytics and timelines (<c>05</c> §8). A business event is not a log
/// record and not an integration event: it is stored, with the unit of work's commit, in <c>yaf_business_events</c>.
/// </summary>
/// <remarks>
/// <c>AddYafApplication</c> registers a recorder that does nothing, unless one is registered already; a context that stores business events
/// replaces it. Record inside a command, so that a rolled-back command records nothing.
/// </remarks>
public interface IBusinessEventRecorder
{
    /// <summary>Records <paramref name="businessEvent"/>.</summary>
    /// <param name="businessEvent">The event, with its dotted code.</param>
    /// <example>
    /// <code language="csharp">
    /// recorder.Record(new BusinessEvent("session.published", session.Id));
    /// </code>
    /// </example>
    void Record(BusinessEvent businessEvent);
}
