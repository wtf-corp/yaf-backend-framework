namespace YAF.Application.BusinessEvents;

// The recorder of a service that stores no business events (05 §8): it drops every event.
internal sealed class NullBusinessEventRecorder : IBusinessEventRecorder
{
    public void Record(BusinessEvent businessEvent) => ArgumentNullException.ThrowIfNull(businessEvent);
}
