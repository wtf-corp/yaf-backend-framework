using YAF.Application.Authorization;
using YAF.Core.Messaging;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The async identity suite on the Registrations API (09 §12 item 2; 15 §5; 06 §8 identity; 16 §3): its four tests, inherited. The event is
// SessionPublishedV1, whose consumer registrations.session-summary sends the [SystemOnly] RefreshSessionSummaryCommand, and the effect is
// the session's summary; the [RequiresPermission] request is GetAttendeeQuery, for an attendee that does not exist. The service has no
// [UserScoped] request until M8, so that test reports itself skipped.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
[Control("S7")]
public sealed class RegistrationsAsyncIdentity(RegistrationsApiHost host) : AsyncIdentity<Program, RegistrationsDbContext>(host)
{
    protected override object PermissionRequest => new GetAttendeeQuery(AttendeeId.New());

    protected override Permission PermissionRequestPermission => Capabilities.Attendees["view"];

    protected override IIntegrationEvent CreateEvent() => new SessionPublishedV1(SessionId.New(), "Event storming", null, 30);

    // The summary is a projection, not an aggregate, so its stamps are read into the type the suite reads them from.
    protected override IQueryable<AggregateData> EffectOf(RegistrationsDbContext db, IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var id = ((SessionPublishedV1)integrationEvent).SessionId.Value;
        return db.SessionSummaries.Where(summary => summary.SessionId == id)
            .Select(summary => new Stamps { CreatedBy = summary.CreatedBy, ModifiedBy = summary.ModifiedBy });
    }

    private sealed class Stamps : AggregateData;
}
