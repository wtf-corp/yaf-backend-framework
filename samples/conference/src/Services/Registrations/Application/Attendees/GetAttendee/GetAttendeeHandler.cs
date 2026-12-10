using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;

/// <summary>Reads the attendee from the read model; the query transaction around it is the pipeline's (04 §3).</summary>
internal sealed class GetAttendeeHandler(IAttendeeReadModel attendees)
    : IRequestHandler<GetAttendeeQuery, Result<GetAttendeeResponse>>
{
    public async ValueTask<Result<GetAttendeeResponse>> HandleAsync(GetAttendeeQuery request, CancellationToken ct)
    {
        var attendee = await attendees.GetAsync(request.Id, ct).ConfigureAwait(false);
        return attendee is null ? Attendee.Errors.NotFound : attendee;
    }
}
