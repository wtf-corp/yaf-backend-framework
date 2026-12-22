using YAF.Application.Authorization;
using YAF.Application.Jobs;
using YAF.Core.Messaging;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Security;

// The async identity suite on the Registrations API (09 §12 item 2; 15 §5; 06 §8 identity; 07 §5 item 1; 16 §3): its tests, inherited. The
// event is SessionPublishedV1, whose consumer registrations.session-summary sends the [SystemOnly] RefreshSessionSummaryCommand, and the
// effect is the session's summary; the [RequiresPermission] request is GetAttendeeQuery, for an attendee that does not exist. The job is the
// fan-out registrations.cancel-registrations-for-session of a new session id, whose handler sends the [SystemOnly]
// ListOpenRegistrationsOfSessionQuery and, in a tenant without registrations, schedules nothing; so the job cases run. The service has no
// [UserScoped] request, so the two tests that send one, as a consumer and from the job, report themselves skipped.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
[Control("S7")]
public sealed class RegistrationsAsyncIdentity(RegistrationsApiHost host) : AsyncIdentity<Program, RegistrationsDbContext>(host)
{
    protected override object PermissionRequest => new GetAttendeeQuery(AttendeeId.New());

    protected override Permission PermissionRequestPermission => Capabilities.Attendees["view"];

    protected override IJob? CreateJob() => new CancelRegistrationsForSession(SessionId.New());

    protected override IIntegrationEvent CreateEvent() => new SessionPublishedV1(Guid.NewGuid(), "Event storming", null, 30);

    // The summary is a projection, not an aggregate, so its stamps are read into the type the suite reads them from.
    protected override IQueryable<AggregateData> EffectOf(RegistrationsDbContext db, IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var id = ((SessionPublishedV1)integrationEvent).SessionId;
        return db.SessionSummaries.Where(summary => summary.SessionId == id)
            .Select(summary => new Stamps { CreatedBy = summary.CreatedBy, ModifiedBy = summary.ModifiedBy });
    }

    private sealed class Stamps : AggregateData;
}
